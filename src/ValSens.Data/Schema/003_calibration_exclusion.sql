-- Schema v3
-- 校準紀錄可「作廢」（例如移動距離填錯）。紀錄永久保留，只是不再納入估計。
ALTER TABLE calibration_record ADD COLUMN excluded INTEGER NOT NULL DEFAULT 0;
