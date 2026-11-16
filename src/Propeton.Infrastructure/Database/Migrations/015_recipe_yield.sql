-- Recipe yield (legacy METREKUP): m3 produced by one batch of this recipe. 0 = not set (analysis falls back to production.max_batch_m3).
ALTER TABLE recipe_forms ADD COLUMN yield_m3 REAL NOT NULL DEFAULT 0;
