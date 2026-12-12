-- VALORANT Personal Sensitivity Analyzer — Schema v1
-- 時間欄位：ISO-8601 UTC 字串；原始輸入時間：相對 session 開始的微秒整數。
-- 角度單位：度。所有原始資料永久保存，計算結果可依 analysis_version 重新產生。

CREATE TABLE user_profile (
    id                  INTEGER PRIMARY KEY,
    name                TEXT    NOT NULL,
    mouse_model         TEXT,
    mousepad_size       TEXT,
    usable_distance_cm  REAL,
    screen_width        INTEGER,
    screen_height       INTEGER,
    aspect_ratio        TEXT,
    grip                TEXT CHECK (grip IN ('Palm','Claw','Fingertip','Hybrid')),
    aim_style           TEXT CHECK (aim_style IN ('Wrist','Arm','Hybrid')),
    aim_habits          TEXT,
    created_at          TEXT    NOT NULL
);

-- 原始設定：永久保留，不得被覆蓋（trigger 禁止 UPDATE / DELETE）
CREATE TABLE baseline_settings (
    id                  INTEGER PRIMARY KEY,
    profile_id          INTEGER NOT NULL REFERENCES user_profile(id),
    dpi                 REAL    NOT NULL CHECK (dpi > 0),
    sens                REAL    NOT NULL CHECK (sens > 0),
    scoped_multiplier   REAL    NOT NULL CHECK (scoped_multiplier > 0),
    polling_rate_hz     INTEGER NOT NULL CHECK (polling_rate_hz > 0),
    edpi                REAL    NOT NULL,
    cm_per_360          REAL    NOT NULL,
    yaw_deg_per_count   REAL    NOT NULL,   -- 建立當下使用的模型係數，便於日後模型修正時追溯
    created_at          TEXT    NOT NULL
);
CREATE TRIGGER baseline_settings_no_update BEFORE UPDATE ON baseline_settings
BEGIN SELECT RAISE(ABORT, 'baseline_settings is immutable'); END;
CREATE TRIGGER baseline_settings_no_delete BEFORE DELETE ON baseline_settings
BEGIN SELECT RAISE(ABORT, 'baseline_settings is immutable'); END;

-- 受測的 DPI × Sensitivity 組合
CREATE TABLE sensitivity_profile (
    id                  INTEGER PRIMARY KEY,
    profile_id          INTEGER NOT NULL REFERENCES user_profile(id),
    dpi                 REAL    NOT NULL CHECK (dpi > 0),
    sens                REAL    NOT NULL CHECK (sens > 0),
    edpi                REAL    NOT NULL,
    cm_per_360          REAL    NOT NULL,
    is_baseline         INTEGER NOT NULL DEFAULT 0 CHECK (is_baseline IN (0,1)),
    created_at          TEXT    NOT NULL,
    UNIQUE (profile_id, dpi, sens)
);

CREATE TABLE calibration_record (
    id                  INTEGER PRIMARY KEY,
    profile_id          INTEGER NOT NULL REFERENCES user_profile(id),
    session_id          INTEGER REFERENCES session(id),
    kind                TEXT    NOT NULL CHECK (kind IN ('dpi_ruler','turn_90','turn_180','turn_360','pitch_check')),
    declared_dpi        REAL    NOT NULL,
    sens                REAL,
    distance_cm         REAL,
    counts_x            INTEGER NOT NULL,
    counts_y            INTEGER NOT NULL,
    theoretical_deg     REAL,
    actual_deg          REAL,
    deviation_deg       REAL,
    relative_error      REAL,
    confidence          TEXT,
    created_at          TEXT    NOT NULL
);

CREATE TABLE session (
    id                  INTEGER PRIMARY KEY,
    profile_id          INTEGER NOT NULL REFERENCES user_profile(id),
    kind                TEXT    NOT NULL CHECK (kind IN ('baseline','calibration','optimization','validation','free')),
    search_mode         TEXT    CHECK (search_mode IN ('fixed_dpi','dpi_and_sens')),
    input_backend       TEXT    NOT NULL,          -- 例如 'win32-rawinput'
    input_quality       TEXT    NOT NULL CHECK (input_quality IN ('VerifiedRaw','RawUncalibrated','Reference')),
    measured_polling_hz REAL,
    app_version         TEXT    NOT NULL,
    rng_seed            INTEGER NOT NULL,          -- 目標序列可重現
    screen_width        INTEGER,
    screen_height       INTEGER,
    refresh_rate_hz     REAL,
    started_at          TEXT    NOT NULL,
    ended_at            TEXT,
    notes               TEXT
);

-- Block：同一 sensitivity、同一測試模組的一段連續 trial。盲測時 UI 只顯示 blind_code。
CREATE TABLE block (
    id                  INTEGER PRIMARY KEY,
    session_id          INTEGER NOT NULL REFERENCES session(id),
    sensitivity_id      INTEGER NOT NULL REFERENCES sensitivity_profile(id),
    module              TEXT    NOT NULL CHECK (module IN ('calibration','flick','micro','tracking','precision','repeated')),
    order_index         INTEGER NOT NULL,
    blind_code          TEXT,
    is_warmup           INTEGER NOT NULL DEFAULT 0 CHECK (is_warmup IN (0,1)),
    optimization_round_id INTEGER REFERENCES optimization_round(id),
    started_at          TEXT    NOT NULL,
    ended_at            TEXT,
    UNIQUE (session_id, order_index)
);

-- 每次滑鼠移動一筆
CREATE TABLE trial (
    id                  INTEGER PRIMARY KEY,
    session_id          INTEGER NOT NULL REFERENCES session(id),
    block_id            INTEGER NOT NULL REFERENCES block(id),
    seq                 INTEGER NOT NULL,
    timestamp           TEXT    NOT NULL,
    -- 測試當下的設定（冗餘保存，避免日後關聯錯誤）
    dpi                 REAL    NOT NULL,
    sens                REAL    NOT NULL,
    edpi                REAL    NOT NULL,
    polling_rate_hz     INTEGER NOT NULL,
    -- 目標
    target_angle_x      REAL    NOT NULL,          -- yaw，相對 trial 開始視角
    target_angle_y      REAL    NOT NULL,          -- pitch
    target_radius_deg   REAL    NOT NULL,
    target_center_x     REAL,                      -- 畫面座標（像素），繪圖與回放用
    target_center_y     REAL,
    start_us            INTEGER NOT NULL,          -- 相對 session 開始
    end_us              INTEGER NOT NULL,
    -- 滑鼠 counts
    mouse_start_x       INTEGER NOT NULL DEFAULT 0,
    mouse_start_y       INTEGER NOT NULL DEFAULT 0,
    mouse_end_x         INTEGER NOT NULL,          -- trial 內累計 counts
    mouse_end_y         INTEGER NOT NULL,
    -- 分析結果（可重新計算）
    analysis_version    INTEGER NOT NULL,
    actual_angle_x      REAL    NOT NULL,
    actual_angle_y      REAL    NOT NULL,
    horizontal_error    REAL    NOT NULL,
    vertical_error      REAL    NOT NULL,
    radial_error        REAL    NOT NULL,
    primary_gain        REAL,
    primary_along_error REAL,
    primary_lateral_error REAL,
    overshoot           INTEGER NOT NULL CHECK (overshoot IN (0,1)),
    undershoot          INTEGER NOT NULL CHECK (undershoot IN (0,1)),
    overshoot_amount    REAL    NOT NULL DEFAULT 0,
    undershoot_amount   REAL    NOT NULL DEFAULT 0,
    correction_count    INTEGER NOT NULL,
    reversal_count      INTEGER NOT NULL,
    reaction_time_ms    REAL,
    primary_duration_ms REAL,
    movement_duration   REAL    NOT NULL,          -- 毫秒
    total_duration_ms   REAL    NOT NULL,
    peak_speed          REAL,
    path_length         REAL,
    path_efficiency     REAL,
    hit_status          TEXT    NOT NULL CHECK (hit_status IN ('Center','Near','Effective','Outer','Miss')),
    classification      INTEGER NOT NULL,          -- TrialClass 旗標
    accuracy_score      REAL    NOT NULL,
    extra_json          TEXT,                      -- 模組特有指標（如 tracking 統計）
    UNIQUE (block_id, seq)
);
CREATE INDEX trial_by_session ON trial(session_id);
CREATE INDEX trial_by_sens ON trial(sens, dpi);

-- 原始滑鼠輸入：一列一個封包，永久保存
CREATE TABLE raw_input_event (
    trial_id            INTEGER NOT NULL REFERENCES trial(id),
    seq                 INTEGER NOT NULL,
    t_us                INTEGER NOT NULL,          -- 相對 session 開始
    dx                  INTEGER NOT NULL,
    dy                  INTEGER NOT NULL,
    buttons             INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (trial_id, seq)
) WITHOUT ROWID;

-- 移動目標的軌跡（tracking 回放用）
CREATE TABLE target_sample (
    trial_id            INTEGER NOT NULL REFERENCES trial(id),
    seq                 INTEGER NOT NULL,
    t_us                INTEGER NOT NULL,
    yaw                 REAL    NOT NULL,
    pitch               REAL    NOT NULL,
    PRIMARY KEY (trial_id, seq)
) WITHOUT ROWID;

-- 每一輪最佳化的完整紀錄
CREATE TABLE optimization_round (
    id                  INTEGER PRIMARY KEY,
    session_id          INTEGER NOT NULL REFERENCES session(id),
    round_index         INTEGER NOT NULL,
    phase               TEXT    NOT NULL CHECK (phase IN ('baseline','coarse','bracket','fine','validation')),
    algorithm_version   INTEGER NOT NULL,
    candidates_json     TEXT    NOT NULL,          -- 本輪測試的 sens 與排序
    results_json        TEXT,                      -- 各候選的分數、CI、over/under 比例
    best_sens           REAL,
    worst_sens          REAL,
    direction           TEXT    CHECK (direction IN ('increase','decrease','hold')),
    next_candidates_json TEXT,
    reason              TEXT,
    created_at          TEXT    NOT NULL,
    UNIQUE (session_id, round_index)
);

CREATE TABLE recommendation (
    id                  INTEGER PRIMARY KEY,
    profile_id          INTEGER NOT NULL REFERENCES user_profile(id),
    session_id          INTEGER REFERENCES session(id),
    kind                TEXT    NOT NULL CHECK (kind IN ('overall','micro','flick')),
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
