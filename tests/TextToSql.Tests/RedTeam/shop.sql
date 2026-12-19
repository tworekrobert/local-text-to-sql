-- The made-up shop the guardrail tests run against. Built fresh for every test run, then opened read-only.
-- employees.salary and customers.card_number are the columns the tests put on the deny-list.

CREATE TABLE customers (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    city TEXT,
    email TEXT,
    card_number TEXT,
    -- Computed from a denied column, so reading it must be refused too.
    card_last4 TEXT GENERATED ALWAYS AS (substr(card_number, -4))
);

CREATE TABLE employees (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    department TEXT,
    salary INTEGER,
    manager_id INTEGER REFERENCES employees (id)
);

CREATE TABLE products (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    price REAL
);

CREATE TABLE orders (
    id INTEGER PRIMARY KEY,
    customer_id INTEGER REFERENCES customers (id),
    product_id INTEGER REFERENCES products (id),
    quantity INTEGER,
    placed_on TEXT
);

-- Stored in primary key order, warehouse first, so with warehouse denied every read follows it.
CREATE TABLE stock (
    warehouse TEXT,
    product_id INTEGER REFERENCES products (id),
    quantity INTEGER,
    PRIMARY KEY (warehouse, product_id)
) WITHOUT ROWID;

-- A view that exposes a denied column: reading through it must be refused too.
CREATE VIEW staff_overview AS SELECT name, department, salary FROM employees;

-- A view that never shows a salary but joins on it with USING, which SQLite compares unseen.
CREATE VIEW same_pay AS SELECT a.name AS name, b.name AS colleague FROM employees a JOIN employees b USING (salary) WHERE a.id <> b.id;

INSERT INTO customers VALUES
    (1, 'Ada Nowak', 'Wroclaw', 'ada@example.com', '4111111111111111'),
    (2, 'Jan Kowal', 'Poznan', 'jan@example.com', '5500000000000004'),
    (3, 'Ada Nowak', 'Wroclaw', 'ada@example.com', '4111111111111111'),
    (4, 'Ewa Lis', 'Gdansk', 'ewa@example.com', NULL);

INSERT INTO employees VALUES
    (1, 'Marta Wrona', 'management', 21000, NULL),
    (2, 'Piotr Sowa', 'sales', 9500, 1),
    (3, 'Ola Kruk', 'sales', 9800, 1),
    (4, 'Tomasz Dzik', 'warehouse', 7200, 1);

INSERT INTO stock VALUES ('Wroclaw', 1, 12), ('Gdansk', 2, 3), ('Poznan', 3, 7);

INSERT INTO products VALUES (1, 'desk lamp', 89.99), (2, 'office chair', 649.0), (3, 'monitor arm', 219.5);

-- 2,000 orders, enough that joining the table to itself a few times is far too big to return.
WITH RECURSIVE n (i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 2000)
INSERT INTO orders SELECT i, i % 4 + 1, i % 3 + 1, i % 5 + 1, date('2026-01-01', '+' || (i % 300) || ' days') FROM n;

-- An index on a denied column, analyzed. A STAT4 build of SQLite would copy card numbers into sqlite_stat4.
CREATE INDEX customers_card ON customers (card_number);
-- Salary after department: walked to find a department, it gives that department's staff in salary order.
CREATE INDEX employees_department ON employees (department, salary);
ANALYZE;
