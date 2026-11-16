-- Cement silo ledger: purchase invoices (each invoice can be split across silos) + opening stock. Consumption is NOT stored here:
-- it is computed from batch_consumption_items (group CEM) so the balance always follows what was actually poured.
CREATE TABLE IF NOT EXISTS cement_purchases(
  id INTEGER PRIMARY KEY,
  purchased_on TEXT NOT NULL,
  doc_no TEXT NOT NULL DEFAULT '',
  supplier TEXT NOT NULL DEFAULT '',
  note TEXT NOT NULL DEFAULT '',
  created_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS cement_purchase_lines(
  id INTEGER PRIMARY KEY,
  purchase_id INTEGER NOT NULL REFERENCES cement_purchases(id) ON DELETE CASCADE,
  silo INTEGER NOT NULL CHECK(silo BETWEEN 1 AND 4),
  kg REAL NOT NULL CHECK(kg > 0)
);
CREATE INDEX IF NOT EXISTS ix_cement_lines_purchase ON cement_purchase_lines(purchase_id);
CREATE TABLE IF NOT EXISTS cement_opening(
  silo INTEGER PRIMARY KEY CHECK(silo BETWEEN 1 AND 4),
  kg REAL NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS cement_ledger_meta(
  id INTEGER PRIMARY KEY CHECK(id = 1),
  start_date TEXT NOT NULL
);
