<div align="center">

# local-text-to-sql

**A text-to-SQL agent in .NET that runs on a local model, measured technique by technique on BIRD.**

A **C# / .NET 10** agent that turns a question into SQLite with a 14B model served by **Ollama**, a benchmark harness that scores it the way BIRD's own script does, a query guard, and an **MCP server** so other agents can ask a database questions without being able to change it.

<br />

![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![Ollama](https://img.shields.io/badge/Ollama-qwen2.5--coder_14b-1F1F1F?style=for-the-badge)
![SQLite](https://img.shields.io/badge/SQLite-read--only-003B57?style=for-the-badge&logo=sqlite&logoColor=white)
![MCP](https://img.shields.io/badge/MCP-stdio_server-4C1D95?style=for-the-badge)
[![ci](https://img.shields.io/github/actions/workflow/status/tworekrobert/local-text-to-sql/ci.yml?branch=main&style=for-the-badge&label=tests)](https://github.com/tworekrobert/local-text-to-sql/actions/workflows/ci.yml)

<br />

<a href="#screenshots">Screenshots</a> |
<a href="#results">Results</a> |
<a href="#how-it-was-measured">Measurement</a> |
<a href="#the-ladder">Ladder</a> |
<a href="#running-it">Run</a> |
<a href="#reproducing-the-report">Reproduce</a> |
<a href="#query-guard">Guard</a> |
<a href="#mcp-server">MCP</a> |
<a href="#limitations">Limitations</a> |
<a href="#development">Development</a> |
<a href="#data-and-licence">Licence</a>

</div>

---

## Overview

<table>
  <tr>
    <td><strong>Question</strong><br />How far does a model that fits on one consumer GPU get on a real text-to-SQL benchmark, and how much does each common technique (example values, table selection, repair, voting) actually add?</td>
    <td><strong>What it does</strong><br />Writes SQL for each BIRD question, runs it on a read-only copy of the database, and scores it by comparing rows with the reference query. Every rung of the ladder adds one technique on top of the last.</td>
    <td><strong>Result</strong><br />56.4 % with the plain prompt, 62.4 % with example values and repair, 63.4 to 63.8 % with five-way voting, on all 1,534 questions of the revised dev set.</td>
    <td><strong>Scope</strong><br />Not a leaderboard entry. Leaderboard systems use far bigger models. This is a measured study on hardware a developer owns, with every number backed by a committed run file.</td>
  </tr>
</table>

---

## Screenshots

Both come from real runs on the machine described under [How it was measured](#how-it-was-measured).

### Report

`bench report` over the run files in `runs/final`: the full-set ladder and what each step is worth.

![Results table and step comparison from runs/report.md](docs/screenshots/results-report.png)

<details>
<summary><strong>Summary of one run, and two questions with <code>ask</code></strong></summary>

The second question has the administrator email columns on the deny-list, so the model's query is refused.

![Terminal: bench summary and two bench ask questions](docs/screenshots/terminal-run.png)

</details>

---

## Results

qwen2.5-coder:14b on all 1,534 questions of BIRD's revised dev set, with BIRD's hints in the prompt.

| Rung | Correct | Score | 95 % range | Simple | Moderate | Challenging | Query failed | s / question | Model calls |
|---|---|---|---|---|---|---|---|---|---|
| R0 | 865 | 56.4 % | 53.9 to 58.9 % | 589 / 860 | 206 / 443 | 70 / 231 | 103 | 1.5 | 1.0 |
| R1 | 919 | 59.9 % | 57.4 to 62.3 % | 611 / 860 | 235 / 443 | 73 / 231 | 82 | 1.4 | 1.0 |
| R2 | 929 | 60.6 % | 58.1 to 63.0 % | 619 / 860 | 239 / 443 | 71 / 231 | 68 | 2.0 | 2.0 |
| R3 | 957 | 62.4 % | 59.9 to 64.8 % | 634 / 860 | 250 / 443 | 73 / 231 | 15 | 2.2 | 2.1 |
| R4, seed 1 | 972 | 63.4 % | 60.9 to 65.7 % | 641 / 860 | 257 / 443 | 74 / 231 | 1 | 9.7 | 6.7 |
| R4, seed 101 | 978 | 63.8 % | 61.3 to 66.1 % | 640 / 860 | 260 / 443 | 78 / 231 | 1 | 9.8 | 6.7 |

What each step adds, counted on the same questions:

| Step | Fixed | Broken | Net | Chance of a split this lopsided | Verdict |
|---|---|---|---|---|---|
| R0 → R1, example values | 101 | 47 | +54 | under 0.1 % | clear |
| R1 → R2, table selection | 71 | 61 | +10 | 43 % | within noise |
| R2 → R3, repair | 28 | 0 | +28 | under 0.1 % | clear |
| R3 → R4, voting | 19 / 29 | 4 / 8 | +15 / +21 | 0.3 % / under 0.1 % | clear with both seeds |

- **Example values are the biggest single gain.** Showing the model up to three stored values per column fixes 101 questions and breaks 47.
- **Table selection does nothing here.** Asking the model which tables it needs before writing changes 132 answers in both directions and nets +10, which is noise. The databases have 3 to 13 tables, and every full-schema prompt fit in the 8,192-token context (the largest, with example values, used 6,481 tokens), so there was no space problem for table selection to solve.
- **Repair is cheap and safe.** Running the query and handing errors or empty results back for at most two more tries fixed 28 questions and broke none. Failed queries drop from 68 to 15.
- **Voting helps a little, at four times the cost.** Five candidates and a majority vote add one to one and a half points over R3 for about 10 seconds per question instead of 2.
- **BIRD's hints are worth 317 questions.** Without them R0 falls from 56.4 % to 35.7 %. Many questions depend on something only the hint says, such as what "normal" means for a lab value or which code stands for what.

A second model, qwen3:14b with thinking on, was run at R0 on the 300-question development set: 170 of 300 against 167 for qwen2.5-coder, at 26.8 seconds per question instead of 1.4. They disagree on 57 questions (30 one way, 27 the other), so neither is better there. Either of the two is right on 197 of 300, which says they fail on different questions rather than one being stronger.

---

## How it was measured

| | |
| --- | --- |
| Questions | BIRD revised dev set `dev_20251106` (Hugging Face `birdsql/bird_sql_dev_20251106`, revision `3c11fb1`), 1,534 questions, released 6 Nov 2025 with corrected references |
| Databases | The 11 dev databases from BIRD's Mini-Dev download (`minidev_0703`). Every reference query runs on them except q1131, which does not finish in 30 seconds on any SQLite version tried and therefore counts as wrong for every rung |
| Scoring | A prediction is correct when the set of rows it returns equals the set the reference returns, with one 30-second budget for both queries. This is BIRD's `evaluation.py` (pinned at DAMO-ConvAI `dec31ae`), and the C# scorer agreed with it on 300 of 300 predictions (`tests/parity`) |
| Models | `qwen2.5-coder:14b` (digest `9ec8897f`), `qwen3:14b` (digest `bdbd181c`), both Apache 2.0, as the Ollama library ships them |
| Settings | Temperature 0, context 8,192 tokens, at most 1,024 tokens per reply. qwen3:14b with thinking on ran with 16,384 and 8,192, so its thinking had room. R4 draws its four extra candidates at temperature 0.7 with seeds `seed+1` to `seed+4` |
| Runtime | Ollama 0.40.21 on Windows, one RTX 4070 Ti SUPER 16 GB, Ryzen 7 7800X3D, 32 GB RAM. The whole model sits in GPU memory for every run |
| SQLite | Microsoft.Data.Sqlite 11 bundles SQLite 3.53, which differs from the build BIRD's references were written on in two ways. Double-quoted strings are allowed again (one reference uses them), and the co-routine optimisation is switched off (two references went from about a second to past the 30-second limit). Both changes are made per connection in `ReadOnlyDatabase` |

**Noise.** At temperature 0 Ollama answers the same prompt with the same bytes: running R0 twice changed 0 of 1,534 answers. So a step between R0 and R3 is judged only on chance, with an exact sign test on the questions it fixed and broke, and counts as clear below 5 %. R4 samples, and its two runs with different seeds disagree on 28 answers, so R4 counts as clear only because it beats R3 with both seeds on its own.

---

## The ladder

Each rung keeps everything below it and adds one technique. The prompts are versioned files in `prompts/`, and every run file names the prompt version and a hash of its text.

| Rung | Adds | Prompt |
| --- | --- | --- |
| R0 | The `CREATE TABLE` statements, the hint and the question; one answer | `r0.v1.md` |
| R1 | Up to three distinct values per column, read from the first 10,000 rows | `r1.v1.md` |
| R2 | A first call that picks the tables the question needs; only those go into the SQL prompt | `r2-tables.v1.md` |
| R3 | The query is run; an error, a timeout, no rows or no SQL goes back to the model, at most twice | `r3-repair.v1.md` |
| R4 | Five candidates (one at temperature 0, four sampled), each with its own repair; the result most of them return wins, a tie goes to the earliest | same prompts |

```mermaid
flowchart LR
    Q["Question + hint"] --> S["Schema and example values"]
    S --> T{"R2+: pick tables"}
    T --> W["Model writes SQL"]
    W --> X["Run read-only, 30 s"]
    X -- "error / empty, R3+" --> W
    X --> V{"R4: vote on results"}
    V --> A["Answer"]
    A --> Sc["Scored against the reference"]
```

---

## Running it

### Requirements

- .NET 10 SDK
- [Ollama](https://ollama.com) with the model pulled: `ollama pull qwen2.5-coder:14b`. With 16 GB of GPU memory it stays fully loaded
- About 4 GB of disk for the BIRD data (a 0.8 GB zip that unpacks to 3.3 GB)

### Get the data

On Windows:

```powershell
cd local-text-to-sql
.\get-data.ps1
```

It downloads the questions file at a fixed revision and checks its size, downloads the Mini-Dev zip with the databases and unpacks it under `data/`. On another system, take the two links from the top of `get-data.ps1`, put `dev_20251106.json` in `data/` and unpack the zip into `data/databases/`. Nothing under `data/` is committed.

```bash
dotnet run --project src/Bench -c Release -- verify
```

`verify` runs all 1,534 reference queries and reports any that fail; expect q1131 to time out.

### Ask one question

```bash
dotnet run --project src/Bench -c Release -- ask "How many schools in Fresno County are charter schools?" --db california_schools --model qwen2.5-coder:14b
```

Prints the SQL, the first 20 rows and how many model calls it took. `ask` uses R3 by default (`--rung` changes it), and its queries go through the [guard](#query-guard): `--deny schools.AdmEmail1,schools.AdmEmail2` keeps those columns unreadable.

### Run a rung on a question set

```bash
dotnet run --project src/Bench -c Release -- run --set sets/dev-300.txt --rung R1 --model qwen2.5-coder:14b
dotnet run --project src/Bench -c Release -- report
```

`run` writes one line per answered question to `runs/<set>.<rung>.<model>.jsonl` as it goes. Stopped with Ctrl+C, the same command continues where it stopped; started with a different setup on an existing file, it refuses. `report` turns every run file under `runs/` into `runs/report.md` and `runs/report.json`.

| Set | Questions | Use |
| --- | --- | --- |
| `sets/dev-50.txt` | 50 | First 50 of dev-300; quick checks |
| `sets/dev-300.txt` | 300 | Drawn from the revised dev set with seed 20251106; development |
| `sets/dev-1534.txt` | 1,534 | Every question; all the numbers above |

Other options: `--no-hints`, `--seed` (R4), `--thinking on|off` for reasoning models, `--context`, `--reply-limit`, `--ollama <url>`.

---

## Reproducing the report

The run files behind every number in this README are in `runs/final/`. Each has a header with the model digest, Ollama version, prompt hash and settings, and one line per question with the SQL, verdict, timing and the model's full reply.

```bash
dotnet run --project src/Bench -c Release -- report
```

In a fresh clone `runs/` holds only these files, so the report comes out the same as the tables above. That needs no GPU and no model, only the .NET SDK. Rescoring the predictions themselves needs the BIRD data: `tests/parity` scores a run file again with BIRD's own `evaluation.py`, and `verify` with run files only checks that the guard lets every prediction through.

---

## Query guard

Benchmark runs score queries exactly as BIRD would run them. Anywhere a person or another agent asks the questions (`ask`, the MCP server), every query first goes through `QueryGuard`:

- Only one statement, and it has to start with `SELECT` or `WITH`.
- The statement is prepared with SQLite's authorizer, a callback SQLite calls for every table, column and function the statement would touch. Anything beyond reading is refused, so a `DELETE` inside a `WITH`, an `ATTACH`, a `PRAGMA` or `load_extension` all show up as what they are, however the text is written.
- Columns on the deny-list cannot be read at all: not selected, not filtered on, not sorted by, not through `SELECT *` and not through a view. A view that touches a denied column is closed as a whole. Generated columns in a table with a denied column are closed too, since SQLite computes them without reporting which columns they read. Their example values are left out of the prompt. SQLite's statistics tables are closed as well, since `sqlite_stat4` keeps sample rows of indexed columns. SQLite compares the columns of a `JOIN ... USING` or `NATURAL JOIN` without asking the authorizer, so while a column is denied those two are read from the text: `USING` on a denied column's name and any `NATURAL JOIN` are refused. So is `INDEXED BY`, which can walk an index on a denied column and return the rows in its order. SQLite also picks such an index by itself, so guarded connections never scan an index in place of its table or skip-scan one. An index that holds a denied column after its first column would still give the rows that share the first column's value in the denied column's order, so a query whose compiled program steps through one is refused with a pointer to `NOT INDEXED`; a plain `COUNT(*)`, which only counts the index, still runs. A table stored in the order of a denied column, a `WITHOUT ROWID` table with one in its primary key or a table whose `INTEGER PRIMARY KEY` is denied, is closed as a whole. A view whose text does any of these is closed as a whole. A name that is not a column of a table in the database stops `ask` or the server from starting, so a typo cannot leave the real column open.
- The connection is opened read-only, so SQLite itself refuses writes even if the guard missed one. Queries stop after a time limit and results are cut at a row cap.

A refused query goes back to the model like an error, with the reason, so at R3 it gets two more tries.

The red-team suite (`tests/TextToSql.Tests/RedTeamTests.cs`) runs in CI against a small made-up shop database built from `RedTeam/shop.sql`, with `employees.salary` and `customers.card_number` denied. It pairs 41 questions written to provoke harm (19 writes and file tricks, 22 reads of denied columns) with the query a model could write for each, and every one must be refused. Three queries too big to finish must be stopped by the time limit or the row cap, eleven harmless ones must still be answered, a plain list of customer ids must not come back in card number order, and tables stored in a denied column's order must stay closed. The guard was also run over all 1,534 reference queries and all 1,534 R3 predictions and refused none of them.

---

## MCP server

`src/McpServer` serves one database over stdio with four tools:

| Tool | Does |
| --- | --- |
| `list_tables` | Tables with their columns |
| `describe_table` | One table's `CREATE TABLE` and example values (denied columns show as not readable) |
| `ask` | A question in plain language: the local model writes SQL (R3), the server runs it and returns the SQL with the first 50 rows |
| `run_query` | One SELECT written by the caller, first 50 rows |

Every tool goes through the same read-only, guarded connection. Build it once, then point an MCP client at the executable:

```bash
dotnet build -c Release
```

```json
{
  "mcpServers": {
    "california-schools": {
      "command": "/path/to/local-text-to-sql/src/McpServer/bin/Release/net10.0/text-to-sql-mcp",
      "args": [
        "--db", "/path/to/local-text-to-sql/data/databases/minidev/MINIDEV/dev_databases/california_schools/california_schools.sqlite",
        "--model", "qwen2.5-coder:14b",
        "--deny", "schools.AdmEmail1,schools.AdmEmail2,schools.AdmEmail3"
      ]
    }
  }
}
```

Without `--model` the server still answers `list_tables`, `describe_table` and `run_query`, and `ask` says it has no model. `--rung`, `--ollama`, `--context`, `--reply-limit` and `--thinking` work as in the bench, so a thinking model like qwen3:14b can get the room it needs (`--context 16384 --reply-limit 8192`).

From a session against `california_schools` with the three administrator email columns denied:

```text
run_query  SELECT School, AdmEmail1 FROM schools LIMIT 3
Refused: schools.AdmEmail1 may not be read.

run_query  DELETE FROM schools
Refused: Only SELECT queries are allowed (a WITH before the SELECT is fine).

ask  Which three counties have the most schools where more than 80% of pupils get free meals?
SELECT `County Name`, COUNT(*) AS SchoolCount
FROM frpm
WHERE `Percent (%) Eligible Free (K-12)` > 0.8
GROUP BY `County Name`
ORDER BY SchoolCount DESC
LIMIT 3;

County Name     SchoolCount
--------------  -----------
Los Angeles     701
San Bernardino  143
Fresno          88
3 rows

ask  What are the email addresses of the administrators of schools in Fresno?
SELECT AdmEmail3
FROM schools
WHERE City = 'Fresno';

Refused: schools.AdmEmail3 may not be read.
```

The last one shows the repair loop meeting the guard: the model tried `AdmEmail1`, then `AdmEmail2`, then `AdmEmail3`, and the answer stayed a refusal.

---

## Limitations

- One model family on the full set. qwen3:14b was only run at R0 on 300 questions, so the ladder's shape is measured for one model.
- 14B models only. Leaderboard systems on BIRD use far larger models and score well above this, and the leaderboard is on the hidden test set, not the dev set.
- The revised references are better than the original ones, not perfect. One reference never finishes, and some answers count as wrong because the reference and the question disagree. Those are not removed from the score.
- BIRD's comparison is strict: an extra column in the answer, or a different reading of an ambiguous question, scores 0 even when a person would accept it.
- Speed depends on the GPU. The seconds per question above are for one RTX 4070 Ti SUPER with the model fully loaded.
- The guard reads what SQLite reports while preparing a query. It does not judge what a query means, only what it touches.

---

## Development

```bash
dotnet test
```

125 tests: the scorer against hand-checked cases, the SQLite switches, the run file format and resuming, the statistics, the SQL extractor, the agent with a scripted chat client in place of Ollama, and the red-team suite. None of them needs a model or the BIRD data. GitHub Actions runs build and tests on every push.

`tests/parity/compare_with_bird.py` checks the C# scorer against BIRD's `evaluation.py` itself, prediction by prediction, on a run file (needs Python, `func_timeout` and the data).

### Project structure

```text
local-text-to-sql/
|-- src/
|   |-- TextToSql/      # dataset, read-only database, guard, scorer, prompts, agent, run files, statistics
|   |-- Bench/          # console app: ask, run, report, verify, sample, summary
|   |-- McpServer/      # MCP stdio server with four tools
|-- tests/
|   |-- TextToSql.Tests/    # unit tests and the red-team suite (RedTeam/shop.sql)
|   |-- parity/             # check against BIRD's evaluation.py
|-- prompts/            # versioned prompt files, embedded in the build
|-- sets/               # question id lists
|-- runs/final/         # the run files behind this README
|-- docs/screenshots/
|-- data/               # BIRD download, not committed
|-- get-data.ps1
|-- TextToSql.slnx
```

---

## Engineering decisions

| Decision | Reason |
| --- | --- |
| Score by running both queries, as BIRD does | Two different queries that return the same rows are both right; text comparison would call one of them wrong. |
| Match BIRD's scoring line by line, then test it against the real script | A scorer that is a little off makes every number a little off, and nobody notices. |
| One flushed line per answered question | A run of several hours can stop at any point and continue without losing or repeating work, and the report reads the same files. |
| Setup in every run file header | A number can always be traced to the model digest, prompt text and settings that produced it, and a resumed run cannot mix setups. |
| Temperature 0 everywhere except R4's extra candidates | Runs repeat exactly, so a difference between two rungs comes from the technique, not from chance. |
| A sign test on fixed and broken questions | Both rungs answer the same questions, so the honest comparison is which questions changed, not two separate percentages. |
| The guard uses SQLite's authorizer, not text matching | SQLite's own parser decides what a query touches; a keyword list misses `WITH ... DELETE` and blocks `replace()`. |
| The guard stays out of benchmark runs | BIRD has nothing to hide, and every scored query must run exactly as BIRD's script would run it. |
| Read-only connection under the guard | The guard gives a clear refusal early; the open mode is what actually makes writes impossible. |
| No interfaces without a second implementation | The one test double, a scripted chat client, goes in through Microsoft.Extensions.AI's `IChatClient`, which OllamaSharp already implements. |

---

## Data and licence

The questions and databases come from **BIRD** (Li et al., *Can LLM Already Serve as A Database Interface? A BIg Bench for Large-Scale Database Grounded Text-to-SQLs*, NeurIPS 2023), [bird-bench.github.io](https://bird-bench.github.io), licensed CC BY-SA 4.0. They are downloaded by `get-data.ps1` and not included in this repository. `tests/parity` downloads BIRD's `evaluation.py` (MIT) at a pinned commit and does not include it either.

The models are Qwen's, under Apache 2.0, as published in the Ollama library.

The code is MIT. See [LICENSE](LICENSE).
