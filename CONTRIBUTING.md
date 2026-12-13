# Contributing to ValSens

[繁體中文說明在下方](#參與開發中文)

## Setup

Requirements: Windows 10/11 and Git. Nothing else needs to be installed system-wide.

```powershell
git clone https://github.com/Rich461123/ValSens.git
cd ValSens
.\setup.ps1                          # portable .NET 10 SDK into .tools\
.\dev.ps1 dotnet test ValSens.sln    # all tests must pass
.\run.ps1                            # build and run; data goes to data\ (git-ignored)
```

If you already have the .NET 10 SDK you can use `dotnet` directly instead of `.\dev.ps1 dotnet`.

## Before opening a pull request

1. `.\dev.ps1 dotnet test ValSens.sln` passes.
2. Changes to math, statistics, scoring or the optimizer come with xUnit tests in `tests/`.
3. UI or text changes: run the layout check in every language and make sure the report says `layout issues 0`:
   ```powershell
   build\app\ValSens.exe --data $env:TEMP\valsens-smoke --smoke view --lang en
   ```
   Repeat with `zh-TW`, `zh-CN`, `ja`, `ko`, `es`, `pt-BR`, `ru`. Always use a separate, throw-away `--data` folder for smoke runs.
4. Database changes go through a new schema migration in `src/ValSens.Data`; never break existing data. Raw input must stay stored so old sessions can be re-analysed.
5. Do not commit `data/`, `*.db`, `settings.json`, `.env` or anything personal.

## Translations

- All strings live in `src/ValSens.Core/Localization/strings.tsv`: the first column is the Traditional Chinese source text, then one column per language. Empty cells fall back to English, then to the source text.
- To try a translation without rebuilding, put an edited copy at `lang\strings.tsv` next to `ValSens.exe`.
- Keep placeholders such as `{0}` and the meaning of numbers and units unchanged.

## Project rules (non-negotiable)

- No reading or writing game memory, no injection, no automatic changes to game settings, nothing that interacts with Vanguard or anti-cheat.
- The browser prototype is not equivalent to native input; do not claim it is.
- Never claim that results guarantee a better win rate or headshot rate.
- Do not copy code from other projects without a compatible license and attribution.

---

## 參與開發（中文）

需求：Windows 10/11 與 Git，其他工具都不會安裝到系統。

```powershell
git clone https://github.com/Rich461123/ValSens.git
cd ValSens
.\setup.ps1                          # 下載可攜式 .NET 10 SDK 到 .tools\
.\dev.ps1 dotnet test ValSens.sln    # 測試必須全部通過
.\run.ps1                            # 建置並執行，資料存在 data\（已被 git 忽略）
```

送出 Pull Request 前：

1. 測試全部通過；動到數學、統計、評分、最佳化的部分要附 xUnit 測試。
2. 改到介面或文字時，用 `--smoke view --lang <語言>` 對 8 種語言跑排版檢查，報告須為 `layout issues 0`；smoke 一律使用另外的暫存 `--data` 資料夾。
3. 資料庫變更要新增 schema migration，不能破壞舊資料，原始輸入必須保留。
4. 不要提交 `data/`、`*.db`、`settings.json`、`.env` 或任何個人資料。
5. 翻譯在 `src/ValSens.Core/Localization/strings.tsv`；可把修改版放在 exe 旁的 `lang\strings.tsv` 免重建測試。

專案原則：不讀寫遊戲記憶體、不注入、不自動改遊戲設定、不與 Vanguard 互動；不宣稱瀏覽器版等同原生輸入；不保證勝率或爆頭率提升；不複製授權不相容的他人程式碼。
