-- 006：block.module 不再限制在固定清單（新增 VALORANT 情境測試：oneshot / twostep / speed / preaim，之後新增模組也不必改 schema）。
-- SQLite 無法修改 CHECK，依官方建議重建資料表（執行時 foreign_keys 已暫時關閉，完成後檢查）。
CREATE TABLE block_new (
    id                  INTEGER PRIMARY KEY,
    session_id          INTEGER NOT NULL REFERENCES session(id),
    sensitivity_id      INTEGER NOT NULL REFERENCES sensitivity_profile(id),
    module              TEXT    NOT NULL CHECK (length(module) BETWEEN 1 AND 32),
    order_index         INTEGER NOT NULL,
    blind_code          TEXT,
    is_warmup           INTEGER NOT NULL DEFAULT 0 CHECK (is_warmup IN (0,1)),
    optimization_round_id INTEGER REFERENCES optimization_round(id),
    started_at          TEXT    NOT NULL,
    ended_at            TEXT,
    opt_stage           TEXT CHECK (opt_stage IN ('baseline','coarse','bracket','fine','validation')),
    battery_index       INTEGER,
    is_anchor           INTEGER NOT NULL DEFAULT 0 CHECK (is_anchor IN (0,1)),
    excluded            INTEGER NOT NULL DEFAULT 0 CHECK (excluded IN (0,1)),
    opt_kind            TEXT CHECK (opt_kind IN ('retest')),
    UNIQUE (session_id, order_index)
);
INSERT INTO block_new (id, session_id, sensitivity_id, module, order_index, blind_code, is_warmup, optimization_round_id,
                       started_at, ended_at, opt_stage, battery_index, is_anchor, excluded, opt_kind)
SELECT id, session_id, sensitivity_id, module, order_index, blind_code, is_warmup, optimization_round_id,
       started_at, ended_at, opt_stage, battery_index, is_anchor, excluded, opt_kind FROM block;
DROP TABLE block;
ALTER TABLE block_new RENAME TO block;
CREATE INDEX idx_block_session ON block(session_id, battery_index);
