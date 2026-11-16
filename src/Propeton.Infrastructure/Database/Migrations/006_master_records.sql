-- 006: legacy "قيد الدخول" master data (customer, site, truck, driver, service, order, material, stock). Fields defined in MasterCatalog.
CREATE TABLE IF NOT EXISTS master_records(
  entity TEXT NOT NULL,
  code TEXT NOT NULL,
  data TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  PRIMARY KEY(entity, code)
);
