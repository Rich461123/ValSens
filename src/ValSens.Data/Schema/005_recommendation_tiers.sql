-- Schema v5
-- 1. 建議分三層：overall（測試時表現最佳）、model（依全部資料擬合曲線的計算推薦）、practical（依實際動作建議使用），另有 micro / flick。
--    SQLite 無法修改 CHECK，重建 recommendation（沒有其他資料表參照它）。
CREATE TABLE recommendation_v5 (
    id                  INTEGER PRIMARY KEY,
    profile_id          INTEGER NOT NULL REFERENCES user_profile(id),
    session_id          INTEGER REFERENCES session(id),
    kind                TEXT    NOT NULL CHECK (kind IN ('overall','model','practical','micro','flick')),
    dpi                 REAL    NOT NULL,
    sens                REAL    NOT NULL,
    edpi                REAL    NOT NULL,
    cm_per_360          REAL    NOT NULL,
    mean_error_deg      REAL,
    overflick_rate      REAL,
    underflick_rate     REAL,
    micro_accuracy      REAL,
    tracking_accuracy   REAL,
    consistency         REAL,
    trial_count         INTEGER NOT NULL,
    ci_low              REAL,
    ci_high             REAL,
    range_low_sens      REAL,                      -- 表現相近（差異不顯著）的區間
    range_high_sens     REAL,
    confidence          TEXT,
    details_json        TEXT,
    created_at          TEXT    NOT NULL
);
INSERT INTO recommendation_v5 SELECT * FROM recommendation;
DROP TABLE recommendation;
ALTER TABLE recommendation_v5 RENAME TO recommendation;
CREATE INDEX idx_recommendation_session ON recommendation(session_id);

-- 2. 使用者可以作廢一整組（例如誤點），紀錄保留但不採用。
ALTER TABLE block ADD COLUMN excluded INTEGER NOT NULL DEFAULT 0 CHECK (excluded IN (0,1));
-- 3. 最佳化結束後加測某個靈敏度：opt_stage 為 NULL、opt_kind = 'retest'。
ALTER TABLE block ADD COLUMN opt_kind TEXT CHECK (opt_kind IN ('retest'));
