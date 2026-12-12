# Phase 1：技術可行性研究與架構評估

**專案**：VALORANT Personal Sensitivity Analyzer
**日期**：2026-12-12
**狀態**：數學模型已實作並通過單元測試；輸入技術已有診斷工具，**待使用者在實際硬體上執行驗證**。

---

## 0. 結論摘要

| 項目 | 結論 | 可信度 |
|---|---|---|
| eDPI、cm/360°、角度公式 | 採用 `deg = counts × sens × 0.07`，已封裝於 `src/core/sensitivity.js`，52 項單元測試通過 | 高（社群一致，但無 Riot 官方文件，見 §1.2） |
| 垂直係數 (pitch) | 假設與 yaw 相同（0.07） | 中，需實機驗證 |
| Scoped Sensitivity 模型 | **Phase 1 不建模**，只保存使用者輸入 | 未驗證 |
| 瀏覽器能否取得 raw counts | Chromium（Chrome / Edge）搭配 `unadjustedMovement` + `pointerrawupdate` 理論上可以；**必須逐台機器實測** | 待驗證（工具已完成） |
| 建議架構 | **Web 優先（為了讓所有人都能用），加上嚴格的輸入品質分級**；核心引擎寫成與平台無關的純函式模組，保留之後加 Windows 原生採集器的空間 | — |

---

## 1. VALORANT 靈敏度模型

### 1.1 採用公式

```
eDPI        = DPI × Sensitivity
deg/count   = Sensitivity × 0.07°
Angle       = Mouse Counts × Sensitivity × 0.07°
cm/360°     = 360 × 2.54 / (DPI × Sensitivity × 0.07)
```

驗算（800 DPI × 0.4）：`914.4 / 22.4 = 40.82 cm`，與公開換算器的 40.8 cm 相符。

### 1.2 係數 0.07° 的證據與限制

- **證據**：各大靈敏度換算器（mouse-sensitivity 類工具、csdb.gg、SteamDB sens converter 等）都用 0.07°/count。CS 的 yaw 是 0.022°，CS→VALORANT 的換算常數 3.181818… 正好等於 0.07 / 0.022，兩者互相佐證。
- **限制**：**沒有找到 Riot 官方公開文件**。因此程式中把係數獨立成常數 `YAW_DEG_PER_COUNT`、`PITCH_DEG_PER_COUNT`，所有計算都經過這兩個常數，日後修正只要改一處。
- **使用者可自行驗證的方法（不碰觸遊戲程式）**：在遊戲練習場對準一個明顯參考物，沿尺移動工具算出的 cm/360° 距離，確認視角剛好轉一圈。這只是使用者自己的手動操作，本工具不會讀取或控制遊戲。Phase 3 的 Calibration Test 會引導使用者做這個動作並記錄結果。

### 1.3 其他模型假設

| 假設 | 說明 | 處理方式 |
|---|---|---|
| 遊戲使用 raw input，無加速、無平滑 | 社群普遍共識，Windows「增強指標準確度」不影響 VALORANT | 本工具同樣使用不經系統加速的輸入，與遊戲對齊 |
| Sensitivity 精度 0.001 | 遊戲設定可輸入到小數點後三位 | 搜尋演算法產生的候選值會四捨五入到 0.001 |
| Pitch = Yaw | 無官方資料 | 常數分開、可獨立修正；Calibration 加入垂直驗證 |
| Scoped multiplier | 放大倍率與 FOV 的關係無可信資料 | 只保存不建模；MVP 不做開鏡測試 |
| 水平 FOV 103°（16:9） | VALORANT 固定 FOV | 本工具自繪場景採用相同 FOV，讓目標的視角大小與畫面位置接近遊戲 |

### 1.4 對搜尋演算法的重要推論

1. **相同 eDPI ⇒ 相同角度/距離比例**，DPI 只影響**角度量化步進**：`step = 0.07 × eDPI / DPI`。例如 280 eDPI：400 DPI 每步 0.049°、1600 DPI 每步 0.01225°。微調目標 0.2° 時，400 DPI 只有約 4 個 count 可用。這是模式 B 要實測的重點；我們**不預設**高 DPI 一定比較好（`quantization()` 已實作並測試）。
2. **最小可察覺差異**：0.325 → 0.335 只差約 3%。精細搜尋階段需要較多試驗次數才能分辨，演算法必須用信賴區間判斷「表現相近」，不能硬選一個最佳值（Phase 5）。

---

## 2. 滑鼠輸入模型

```
手部位移(cm) ─▶ 感測器 ─(實際 DPI，可能與標示值偏差 ±5–10%)─▶ counts
          ─▶ USB 回報（Polling Rate：125–8000 Hz，每次回報累計的 counts）
          ─▶ OS Raw Input (WM_INPUT) ─▶ 遊戲／本工具
```

- **DPI ≠ Polling Rate**：DPI 決定每 cm 有幾個 count；Polling Rate 只決定這些 count 多久送一次。總 count 數與 Polling Rate 無關，只影響時間解析度。
- **標示 DPI 不一定準確**：所以需要用尺做實測校準（§5），並把「實測 DPI」和「宣稱 DPI」分開保存。
- **Windows 指標速度 / 增強指標準確度**：只影響游標，不影響 raw input。

---

## 3. Windows Raw Input（原生方案技術要點）

- 用 `RegisterRawInputDevices`（UsagePage 0x01、Usage 0x02，加上 `RIDEV_INPUTSINK`）接收 `WM_INPUT`。
- `RAWMOUSE.lLastX / lLastY` 在 `MOUSE_MOVE_RELATIVE` 時就是**未經處理的 counts**。
- 高回報率（4000–8000 Hz）應使用 `GetRawInputBuffer` 批次讀取，以免訊息佇列塞住。
- 時間戳：系統只提供訊息處理時間（可用 QPC），**沒有硬體時間戳**。但移動誤差是用 counts 總和計算的，時間只影響速度與時長的估計。
- 這與遊戲讀取滑鼠的方式相同，所以準確度最高。

---

## 4. 網頁輸入能力與限制

| 能力 | API | 支援情況 | 風險 |
|---|---|---|---|
| 相對移動 | Pointer Lock (`movementX/Y`) | 所有主流瀏覽器 | 預設**經過系統加速與縮放** |
| 關閉系統加速 | `requestPointerLock({ unadjustedMovement: true })` | Chrome / Edge 88+（Windows、macOS、ChromeOS） | Firefox / Safari 不支援，或支援不完整 |
| 每筆原始事件 | `pointerrawupdate` | Chromium 77+，需 secure context | 1000 Hz 以上可能被合併 |
| 合併事件還原 | `getCoalescedEvents()` | 多數瀏覽器 | 作為後備方案 |
| 渲染 | Canvas 2D / WebGL | 全部 | 畫面更新受 rAF 與螢幕更新率限制，但**輸入取樣與畫面更新無關** |

**已知風險**：

1. `movementX` 的單位規格沒有明確定義。開啟 unadjustedMovement 時 Chromium 會讀取 WM_INPUT，數值應等於 counts；沒開啟時可能被 Windows 顯示縮放影響而出現**小數**。
2. Firefox 在 Windows 上曾有 pointer lock 期間游標重置事件混入資料的問題（Bugzilla 2055058，已修復）。
3. 時間戳精度可能被降低（防側通道攻擊），只影響時間類指標。

**對策：輸入品質分級（實作在 `tools/input-probe.html`，之後會放進主程式）**

| 等級 | 條件 | 結果標示 |
|---|---|---|
| ✅ Verified Raw | unadjustedMovement 啟用、delta 全部為整數、實測 DPI 與宣稱值偏差 ≤ 3%、回報率 ≥ 設定值 85%（上限 1000 Hz） | 「瀏覽器原始輸入實測」 |
| ⚠ Reference | 任一條件不符 | 「參考用，可能受系統加速或縮放影響」 |

所有報告都會標註：**本結果是瀏覽器內的模擬測試，不等於 VALORANT 遊戲內的實測。**

---

## 5. DPI 校準方法

1. 把尺貼在滑鼠墊上，沿尺移動已知距離 D cm（建議 10 cm），按空白鍵標記起點和終點。
2. `實測 DPI = |counts| / D × 2.54`。
3. 做 ≥ 3 次，計算平均、標準差、變異係數（CV）：CV < 3% 為高可信度，< 6% 為中。
4. 同時記錄垂直漂移，用來判斷移動是否走直線。
5. 實測 DPI 會另外保存，**不覆蓋**使用者輸入的宣稱 DPI。計算以宣稱 DPI 為主（因為遊戲實際吃的是硬體送出的 counts，兩者比例相同），偏差太大時提醒使用者。

> 重要：誤差分析用的是 **counts → 角度**（`counts × sens × 0.07`），**不需要 DPI**。DPI 只在換算 cm/360° 和實體距離時用到。所以就算 DPI 標示不準，角度誤差分析仍然正確。

---

## 6. 角度與畫面座標換算

- 使用直線透視投影：`x = f · tan(yaw)`，`f = (W/2) / tan(HFOV/2)`；pitch 也同樣計算（實作在 `src/core/projection.js`）。
- 103° @ 16:9 對應垂直 FOV 為 70.53°（已測試）。
- **所有誤差都在角度空間計算**（水平誤差 = 實際 yaw − 目標 yaw），和解析度無關；像素只用於繪圖。
- 大角度或高仰角時，徑向誤差另外提供大圓夾角 `angularDistance()`，小角度時兩者一致（已測試）。

---

## 7. 架構比較

| 評估面向 | A. Windows Native（C#/.NET + Raw Input） | B. Web（瀏覽器） |
|---|---|---|
| 輸入精度 | ★★★★★ 與遊戲相同的 WM_INPUT counts | ★★★★☆ Chromium + unadjusted 時應相同，其他瀏覽器較差 |
| 原始資料取得 | 完整，支援 8000 Hz | 約 1000 Hz 以內較可靠 |
| 延遲 | 低 | 多約 1 個畫格，**只影響時間指標，不影響角度誤差** |
| 資料保存 | SQLite 原生 | SQLite WASM + OPFS，或 IndexedDB；可匯出 .sqlite / CSV / JSON |
| 普及性（「所有人都能用」） | ★★☆☆☆ 只限 Windows、需安裝、可能被防毒誤判 | ★★★★★ 打開網址即可，跨平台 |
| 開發難度 | 中高（目前環境沒有 .NET SDK） | 中 |
| 維護成本 | 中 | 低 |
| 擴充性 | 好 | 好；核心引擎可在兩邊共用 |

### 7.1 建議：Web 優先 + 輸入分級 + 可抽換的採集層

你的目標是「讓所有人都能用」，而 Chromium 的 unadjustedMovement 已經能提供接近原生的 raw counts，所以建議：

1. **核心引擎（數學、誤差分析、統計、最佳化）寫成純函式模組**，不依賴 DOM，可以完整做單元測試，未來也能移植。
2. **輸入採集層抽象成 `InputSource` 介面**：目前實作 `BrowserPointerLockSource`；未來可加 `NativeRawInputSource`（小型 Windows 採集程式透過本機 WebSocket 傳送 WM_INPUT counts），讓追求最高精度的使用者也能用。
3. **每筆 Session 都記錄輸入品質等級**，未達 Verified Raw 的資料會在報告中標記。

如果實測（§8）發現 Chromium 在一般 Windows 機器上**無法**穩定提供整數 counts，就會依 prompt 的原則改成 Windows 原生優先。

---

## 8. 待使用者執行的驗證（Phase 1 驗收）

```
cd <專案資料夾>
python -m http.server 8765
```

1. 單元測試：開啟 <http://localhost:8765/tests/>，應顯示 `PASS 52 / FAIL 0`（headless Edge 已驗證通過）。
2. 輸入診斷：用 **Chrome 或 Edge** 開啟 <http://localhost:8765/tools/input-probe.html>，確認：
   - Unadjusted Movement：已啟用
   - 所有 delta 為整數：是
   - 估計回報率接近滑鼠設定（例如 1000 Hz）
   - 用尺做 3 次 10 cm 校準，偏差 ≤ ±3%、可信度為「高」
3. （選做）在 Windows 設定中把顯示縮放改成 125% / 150% 再測一次，確認 delta 仍為整數。

---

## 9. Phase 2 預告（系統架構）

- 資料模型：UserProfile、BaselineSettings（不可變）、SensitivityProfile、Session、Trial、RawInputEvent、CalibrationRecord、OptimizationRound、Recommendation。
- 誤差模型：每個 Trial 拆成「第一次停止點」（ballistic 階段，用來判斷 overflick / underflick）和「最終停止點」（修正後），區分系統性偏差（平均值）和隨機誤差（標準差）。
- 最佳化：粗搜 → 縮小區間 → 精搜 → 驗證；搭配 Gaussian Process 代理模型、bootstrap 信賴區間和多目標 Pareto 篩選。

---

## 10. 現有方案調查（2026-12-12）

| 方案 | 類型 | 優點 | 不採用的原因 |
|---|---|---|---|
| Aimlabs Sensitivity Finder | 商業、原生 | 最成熟、會記錄 over/under flick | 閉源黑盒、部分功能需付費 Pro、不能匯出逐筆原始資料 |
| 3D Aim Trainer Sensitivity Finder | 商業、網頁 | 2–5 分鐘即可完成 | 測試時間短、受瀏覽器輸入限制 |
| Oblivity | 商業、原生 | 每輪自動調整靈敏度 | 閉源 |
| Zerowack/Aim-trainer (Valtrainer) | 開源 C++/raylib | 使用 Raw Input、103° Hor+、處理畫格間所有封包、18 次盲測後擬合曲線 | 無授權條款、1 星、沒有社群驗證 |
| MariosMoustakidis/sens-finder | 開源 Unity/C# | 分析第一段甩槍移動、阻尼調整步長 | 無授權條款、只有 2 個 commit |
| Fairoz007/valorant.sensitivity | 開源 React/Three.js | 多階段搜尋 | 無授權條款、網頁輸入 |
| yuumuu/aimfinder | 開源網頁 (MIT) | 有授權 | PSA 方法、10 個凍結的變體，品質參差 |
| ediiloupatty/val (AIMKU) | 開源網頁 | 0.07 yaw | 無授權條款、是訓練器不是靈敏度搜尋工具 |

**結論**：沒有可以直接使用的成熟開源方案。沒有授權條款的程式碼依法不能複製，只能參考設計概念，而且它們的說法都需要我們自己驗證。
**架構修正**：VALORANT 只能在 Windows 執行，所以做 Windows 原生版不會減少 VALORANT 玩家的可用範圍，而且原生 Raw Input 最接近遊戲手感 ⇒ **改為 Windows 原生優先**。

## 參考資料

- 靈敏度換算器（0.07° yaw、cm/360 公式、800 DPI × 0.4 = 40.8 cm）：recharge.com sensitivity converter、csdb.gg CS2→VALORANT、SteamDB sens converter
- Disable mouse acceleration（unadjustedMovement）：https://web.dev/articles/disable-mouse-acceleration
- Pointer Lock 2.0：https://www.w3.org/TR/pointerlock-2/
- MDN Pointer Lock API：https://developer.mozilla.org/en-US/docs/Web/API/Pointer_Lock_API
- Firefox pointerrawupdate 問題：https://bugzilla.mozilla.org/show_bug.cgi?id=2055058
