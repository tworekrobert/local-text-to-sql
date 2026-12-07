"""Checks the C# scorer against BIRD's own evaluation.py, one prediction at a time.

evaluation.py prints only totals, so each prediction is scored here with its execute_model
function, unchanged, and compared with the verdict the C# run file recorded. Then the script is
also run the normal way on the same predictions, and its total has to match too.

    python tests/parity/compare_with_bird.py runs/dev-300.R0.qwen2.5-coder-14b.jsonl

Needs: pip install func_timeout (evaluation.py imports it).
"""
import importlib.util
import json
import pathlib
import re
import sqlite3
import subprocess
import sys
import tempfile
import urllib.request

# The last commit that changed evaluation.py; pinned so the reference never moves.
EVALUATION_URL = ("https://raw.githubusercontent.com/AlibabaResearch/DAMO-ConvAI/"
                  "dec31ae335d7a5168ee17d5cc40c105e0da66d4e/bird/llm/src/evaluation.py")
TIMEOUT = 30.0

root = pathlib.Path(__file__).resolve().parents[2]


def official_script():
    cached = root / "data" / "bird_evaluation.py"
    if not cached.exists():
        urllib.request.urlretrieve(EVALUATION_URL, cached)
    spec = importlib.util.spec_from_file_location("bird_evaluation", cached)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module, cached


def database_folder():
    paths = [p for p in (root / "data").rglob("*.sqlite") if "__MACOSX" not in p.parts and not p.name.startswith("._")]
    folders = {p.parent.parent for p in paths}
    if len(folders) != 1:
        sys.exit(f"Expected one folder holding <db>/<db>.sqlite, found {sorted(map(str, folders))}")
    return folders.pop()


def one_line(sql):
    return re.sub(r"[\r\n\t]+", " ", sql).strip()


def main(run_path):
    lines = [json.loads(l) for l in pathlib.Path(run_path).read_text(encoding="utf-8").splitlines() if l.strip()]
    header = next(l["run"] for l in lines if l["type"] == "header")
    answers = [l for l in lines if l["type"] == "answer"]
    questions = {q["question_id"]: q for q in json.loads((root / "data" / header["questions_file"]).read_text(encoding="utf-8"))}
    databases = database_folder()
    evaluation, script_path = official_script()

    print(f"Python {sys.version.split()[0]}, SQLite {sqlite3.sqlite_version}, evaluation.py at dec31ae")
    print(f"{run_path}: {len(answers)} predictions")

    disagreements = []
    for n, answer in enumerate(answers):
        question = questions[answer["question_id"]]
        db = question["db_id"]
        predicted = answer["sql"] or ""
        official = evaluation.execute_model(predicted, question["SQL"], str(databases / db / f"{db}.sqlite"), n, TIMEOUT)["res"]
        ours = 1 if answer["verdict"] == "correct" else 0
        if official != ours:
            disagreements.append((answer, official))

    agreed = len(answers) - len(disagreements)
    print(f"per prediction: agree on {agreed} of {len(answers)}")
    for answer, official in disagreements:
        print(f"  q{answer['question_id']} ({answer['db_id']}): C# says {answer['verdict']}, "
              f"evaluation.py says {'correct' if official else 'wrong'}")
        print(f"    {answer['sql']}")
        if answer.get("error"):
            print(f"    C# error: {answer['error']}")

    # The same predictions through the script's own command line, in the file layout it expects.
    with tempfile.TemporaryDirectory() as folder:
        folder = pathlib.Path(folder)
        predictions = {str(i): f"{a['sql'] or ''}\t----- bird -----\t{a['db_id']}" for i, a in enumerate(answers)}
        (folder / "predict_dev.json").write_text(json.dumps(predictions), encoding="utf-8")
        # One query per line, tab before the database name: line breaks and tabs inside a query become spaces.
        gold = [one_line(questions[a["question_id"]]["SQL"]) + "\t" + a["db_id"] for a in answers]
        (folder / "dev_gold.sql").write_text("\n".join(gold) + "\n", encoding="utf-8")
        (folder / "dev.json").write_text(json.dumps([questions[a["question_id"]] for a in answers]), encoding="utf-8")
        output = subprocess.run(
            [sys.executable, str(script_path), "--predicted_sql_path", f"{folder}/", "--ground_truth_path", f"{folder}/",
             "--data_mode", "dev", "--db_root_path", f"{databases}/", "--diff_json_path", str(folder / "dev.json"),
             "--meta_time_out", str(TIMEOUT)],
            capture_output=True, text=True, check=True).stdout
    total = float(re.search(r"accuracy\s+[\d.]+\s+[\d.]+\s+[\d.]+\s+([\d.]+)", output).group(1))
    ours_total = 100 * sum(a["verdict"] == "correct" for a in answers) / len(answers)
    print(f"evaluation.py as a script: {total:.2f} %   C# run file: {ours_total:.2f} %")

    if disagreements or abs(total - ours_total) > 0.005:
        sys.exit(1)
    print("scorer matches evaluation.py on every prediction")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(sys.argv[1])
