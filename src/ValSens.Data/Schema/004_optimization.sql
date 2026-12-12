-- Schema v4
-- 最佳化：每個 block 記錄所屬階段與 battery 編號（一個 battery = 同一 sens 的甩槍 / 微調 / 精準 / 追蹤 4 個 block）。
-- 規劃器只依賴已完成的 battery，因此中斷後可以從資料庫精確接續。
ALTER TABLE block ADD COLUMN opt_stage TEXT CHECK (opt_stage IN ('baseline','coarse','bracket','fine','validation'));
ALTER TABLE block ADD COLUMN battery_index INTEGER;
ALTER TABLE block ADD COLUMN is_anchor INTEGER NOT NULL DEFAULT 0 CHECK (is_anchor IN (0,1));
CREATE INDEX idx_block_session ON block(session_id, battery_index);
CREATE INDEX idx_recommendation_session ON recommendation(session_id);
