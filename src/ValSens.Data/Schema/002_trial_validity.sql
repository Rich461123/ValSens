-- Schema v2
-- 1. 原始封包標記是否在背景接收（Windows 11 會限速合併背景程式的 raw input）
-- 2. trial 的有效性、暖身與逾時標記；無效 trial 永久保存但不納入分析
-- 3. calibration_record 的測量方式描述

ALTER TABLE raw_input_event ADD COLUMN background INTEGER NOT NULL DEFAULT 0;

ALTER TABLE trial ADD COLUMN is_warmup     INTEGER NOT NULL DEFAULT 0;
ALTER TABLE trial ADD COLUMN timed_out     INTEGER NOT NULL DEFAULT 0;
ALTER TABLE trial ADD COLUMN valid         INTEGER NOT NULL DEFAULT 1;
ALTER TABLE trial ADD COLUMN invalid_reason TEXT;

ALTER TABLE session ADD COLUMN completed INTEGER NOT NULL DEFAULT 0;
