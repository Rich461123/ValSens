# ValSens — VALORANT Personal Sensitivity Analyzer

**English** · [繁體中文](README.zh-TW.md)

ValSens finds the VALORANT sensitivity that suits *you*, using your own mouse input. It measures the angular error of every aim, compares candidate sensitivities in blind tests, and uses statistics plus an adaptive search to recommend a value.

> ValSens is completely independent of VALORANT. It does not read or write game memory, does not inject anything, does not change game settings and does not interact with Vanguard. It only reads raw mouse input, the same counts the game reads.
> Results reflect your performance inside this tool. They are **not** a guarantee of a better win rate or headshot rate.

- Windows 10 / 11, native app (C# / .NET 10, raylib for 3D, Windows Raw Input).
- VALORANT model: yaw 0.07° per count × sensitivity, 103° horizontal FOV. Angles are independent of resolution.
- Every raw input event is stored permanently (SQLite), so results are always re-analysed from raw data when the analysis improves.
- UI languages: 繁體中文, English, 简体中文, 日本語, 한국어, Español, Português (Brasil), Русский.

## Download and use (no development tools needed)

1. Open the [Releases](../../releases) page and download the latest `ValSens-<version>-win-x64.zip`.
2. Extract it to any folder, for example `D:\ValSens\` (avoid `Program Files`, the app writes its data next to itself).
3. Run `ValSens.exe`. No installer and no .NET installation are needed. Windows SmartScreen may warn because the file is not code-signed: choose *More info → Run anyway*.
4. Your data is stored in the `data\` folder next to `ValSens.exe`. Keep this folder when you update: extract the new version and copy the old `data\` folder into it.

Press **Esc** to go back; the main menu explains each step. To uninstall, delete the folder.

## Build from source

```powershell
.\setup.ps1   # once: downloads a portable .NET 10 SDK into .tools\ (no admin rights, nothing installed system-wide)
.\run.ps1     # builds and starts the app full-screen; your data is stored in data\
```

If you already have the .NET 10 SDK installed you can also run `dotnet run --project src\ValSens.App -c Release -- --data data`.

1. **Setup**: enter your in-game DPI, sensitivity, scoped multiplier and polling rate. This becomes your permanent baseline.
2. **Calibration**: measure your real DPI with a ruler (15–20 cm, 3+ times recommended); optionally verify with 90/180/360° turns.
3. **Test modules**: basic tests and VALORANT scenarios (see below).
4. **Find the best sensitivity**: about 19 sets × 90 s (30–40 min, can be paused and resumed). Recommendations are shown when it finishes.
5. **Results**: per-module history, always re-analysed from raw input.
6. **Settings**: language, resolution, crosshair (style, length, thickness, gap, dot, colour, outline), targets and scene, move back to the start point after each trial (the view is never snapped back: a cyan ring, or an edge arrow when it is off screen, shows where the start point is, and the next trial waits until you are within 2°), tracking speed. Stored in `data\settings.json`.

## Test modules

| Group | Module | What it measures | Time |
|---|---|---|---|
| Basic | Flick | 3°–90° targets: distance judgement of the first flick and correction | ~2 min |
| Basic | Micro | 0.2°–3° targets in any direction: fine control | ~1.5 min |
| Basic | Limits check | Hand jitter and click push while holding still (sets the upper limit), and whether 120°–180° turns need a mouse lift (sets the lower limit). Not scored; limits the optimization search range | ~1.5 min |
| Basic | Scoped flick | Flicks with a 2.5× zoomed view (Operator / Marshal) at five scoped multipliers to find the one that suits you. Needs one in-game measurement first (see below) | ~4 min |
| Basic | Tracking | Strafing target with stops and speed changes (slow / medium / fast, up to 12 / 18 / 30°/s) | ~1 min |
| Scenario | Pre-aim | Corner peeks: how far the crosshair is from the head when the enemy appears, and reaction time | ~2 min |
| Scenario | One-step / two-step aim | Humanoid target, headshots only: can you land on the head directly, and how long does correcting take | ~1.5 min |
| Scenario | Speed aim | The target disappears quickly; a staircase finds the shortest exposure you can reliably headshot | ~1.5 min |
| Scenario | Multi-target | 2–3 heads close together (2.5°–6° apart): double and triple kills, target switching | ~2 min |

Basic tests feed the sensitivity optimization. Scenario tests describe *how* you aim and are not part of the optimization score.

**Testing a chosen sensitivity**: on the Test modules screen, enter any value in *Test sensitivity*. Every module then uses it (the header and intro show "chosen sensitivity"); *Use baseline* switches back. *Run all in order* runs all 9 modules one after another (~20 min); press Space for the next one or R to stop. The results history labels each run with its sensitivity, so you can compare values. The value is not saved between launches. The limits check measures physical distance, so it is valid at any test sensitivity; the scoped flick stores the hipfire sensitivity used, so its multiplier conversion stays correct.

### Module review (v0.7)

Data from real optimization runs showed several modules measuring the same thing:

- The "precision" (small target) module was strongly correlated with flick, so it is merged into **Positioning** (flick + small targets, weighted by shot count).
- "Consistency" correlated with flick (r = 0.65) and "correction efficiency" was its mirror image (r = −0.56). Both are now shown for information only and are not scored.
- The A–B back-and-forth module and the separate one-step module were removed; one-step and two-step aim are merged into one scenario.
- Old results from removed modules remain viewable in the Results screen.

## Sensitivity optimization

Each set uses one candidate sensitivity: flick 18 (+3 adaptation), micro 12, small targets 8, tracking 2 × 6 s. All candidates see the same targets in shuffled order. Tracking draws 2 of 6 routes per set with random mirroring. Candidates are shown only as codes (blind test) and revealed at the end.

| Stage | Method |
|---|---|
| Range | Original × [0.6, 1.6], narrowed by the limits check: the upper limit keeps hand jitter + click push within 0.1° (jitter is measured in counts, a physical distance, so it scales with sensitivity); if ≥ 25% of 180° turns need a lift, the lower limit makes a 180° turn fit the distance moved before lifting. The original is always kept in range |
| Baseline | Original sensitivity × 2 sets; this defines 50 points for speed |
| Coarse search | Original × 0.70 / 0.84 / 1.00 / 1.19 / 1.41, random order |
| Narrowing | Region where confidence intervals overlap the best; 3 more points (quadratic vertex first), re-test best and original |
| Fine search | Gaussian process (RBF) + expected improvement picks 2 points, plus anchors; candidates ≥ 3% apart |
| Verification | Best vs original (or runner-up) in an ABBA blind test |

- **Score weights**: Positioning 50, Micro 35, Tracking 15. Target modules are half accuracy and half Fitts throughput relative to your own baseline (capped at 100), so being fast alone does not earn points.
- **Safeguards**: candidates dominated on every module are excluded (Pareto). A drop of more than 10 points on any module versus the original is penalised. Candidates with a single set are down-weighted.
- **Three-tier recommendation**:
  1. *Best in test*: the highest-scoring verified candidate, with the 95% CI of its difference from the control. If the CI includes 0, the result is labelled "similar performance".
  2. *Model estimate*: peak of a GP curve fitted to all sets (may fall between tested values).
  3. *Recommended to use*: among similar candidates, the one with the smallest adapted first-flick bias, most one-step hits, least click drift, most stable between sets and closest to the original.
- **Feel analysis**: each candidate's flicks are split into first and second half. Overshooting only in the first half means you were still adapting; overshooting throughout means the sensitivity is too fast for you.
- **Re-tests**: Backspace voids the last trial, R voids a whole set, and after completion any candidate can get an extra set.
- **Warm-up / fatigue correction**: the original sensitivity is re-tested as an anchor. If its score changes significantly over time (|slope| > 2 SE), every candidate's score is corrected to the same point in time (at most ±6 points), so candidates tested early or late are not favoured. A 15% drop suggests a break; a break reminder appears every 8 minutes.
- **Direction signals** (a direction needs at least two agreeing votes): score-curve slope, adapted first-flick bias, micro reversals rising with sensitivity, large-angle corrections rising at lower sensitivity, and click drift rising with sensitivity.

### Metrics

- **Error**: angle between the final crosshair position and the target centre, split into horizontal / vertical, mean (systematic bias) and SD (random error).
- **Gain**: first-movement distance ÷ target distance (> 1 overshoot, < 1 undershoot), modelled as g = a + b·ln(D/Dref).
- **Throughput** (Fitts effective throughput, ISO 9241-9, bits/s): combines speed and accuracy; effective width = 4.133 × SD of the endpoint along the movement direction.
- **Tracking**: time on target, RMS error, lag (ms), speed ratio, overshoot at direction changes.
- **Click drift**: crosshair movement in the last 40 ms before the click, counted only when you had already stopped (path ≤ 15% of target radius from 120 to 40 ms before). Shown as % of target radius; "pushed out" = on target 40 ms before the click but off target when it fired.
- **Warm-up / fatigue in a single test**: accuracy of the first third vs the last third of trials (Welch SE, significant at > 2 SE).
- **Multi-target**: all-killed rate, double / triple kill time, transfer time vs first shot, transfer one-step rate, misses per kill.

## Scoped multiplier

Riot has not published how scoped sensitivity is converted, and third-party sites disagree, so ValSens does not use any formula from the web. Instead:

1. **In-game measurement**: in the Range with the Operator, measure how many cm of mouse movement turn a full circle, once hipfire and once scoped (first zoom). Only the ratio is used: scoped degrees per count = hipfire degrees per count × (hipfire cm ÷ scoped cm). Using the same ruler for both cancels most ruler and DPI error. The hipfire value is also checked against theory; a difference above 10% triggers a warning.
2. **Test**: five candidates at 0.7× / 0.84× / 1.00× / 1.19× / 1.42× your current multiplier, two sets each (2 warm-up + 6 targets at 2°–18°), in a shuffled then reversed order to cancel warm-up and fatigue. The view is zoomed 2.5× (the Operator's listed zoom; this only affects the picture, not the conversion). Candidates are shown as codes A–E.
3. **Recommendation**: each target scores half accuracy and half time (time-outs score 0). A change is suggested only if the best candidate beats your current multiplier by more than 2 standard errors; if a quadratic fit over log(multiplier) peaks next to the best candidate, the peak is used.
4. **Linked to the sensitivity recommendation**: the result is stored as *scoped cm/360°* (the physical feel), not as a multiplier. Every sensitivity recommendation card, the usage tab and the home screen show the multiplier that keeps that scoped feel at that sensitivity, so changing your hipfire sensitivity never silently changes your scoped aim.

## Languages and translations

- The source language is Traditional Chinese. All UI text lives in [`src/ValSens.Core/Localization/strings.tsv`](src/ValSens.Core/Localization/strings.tsv) (one row per text, one column per language).
- English and Simplified Chinese cover everything. Japanese, Korean, Spanish, Portuguese (Brazil) and Russian cover the interface; long explanations fall back to English. Translations were machine-assisted, so reviews by native speakers are very welcome.
- To test or improve a translation without rebuilding, copy `strings.tsv` to `lang\strings.tsv` next to `ValSens.exe` and edit it; it overrides the built-in table.
- Choose the language in Settings → General, or start with `--lang en` (also `zh-TW`, `zh-CN`, `ja`, `ko`, `es`, `pt-BR`, `ru`).
- Missing translations fall back to English, then to the source text. Placeholders such as `{0}` must be kept.

## Diagnostics

```
ValSens.exe --input-check report.txt          # Raw Input and cursor-lock compatibility check
ValSens.exe --data <folder> --smoke            # runs every module with injected input (use a separate folder!)
ValSens.exe --data <folder> --smoke optimize   # shortened optimization including pause / resume
ValSens.exe --data <folder> --smoke view       # screenshots of every screen plus an automatic layout check (layout-issues.txt)
ValSens.exe --lang <code>                      # override the UI language
```

## Development

```powershell
.\dev.ps1 dotnet build ValSens.sln
.\dev.ps1 dotnet test ValSens.sln
.\dev.ps1 dotnet run --project src\ValSens.Probe -c Release              # native mouse input diagnostics
.\dev.ps1 dotnet run --project src\ValSens.Probe -c Release -- --selftest   # Raw Input end-to-end self-test
```

`dev.ps1` points .NET, NuGet and MSBuild at the portable SDK in `.tools\`. Environment variables only apply for the duration of the command. To remove everything, delete `.tools\`. (NuGet always creates one empty marker file in `%LOCALAPPDATA%\NuGet\Migrations\`; it can be deleted.)

```
src/ValSens.Core/            platform-independent core (math model, statistics, input and error analysis, optimization, localization)
src/ValSens.Data/            SQLite database and schema migrations
src/ValSens.Input.Windows/   Windows Raw Input capture
src/ValSens.Probe/           native mouse input diagnostics
src/ValSens.App/             app (raylib 3D scene, test modules, result screens)
tests/                       xUnit tests
docs/                        research and design notes (Traditional Chinese)
web-prototype/               Phase 1 browser prototype (reference only; the browser is not equivalent to native input)
```

### Contributing

Issues and pull requests are welcome, especially:

- translations: edit `src/ValSens.Core/Localization/strings.tsv` (or test your changes without rebuilding through `lang\strings.tsv` next to the exe), then run `--smoke view` to check the layout;
- new test modules or analysis improvements, with xUnit tests for any change to the math or statistics.

See [CONTRIBUTING.md](CONTRIBUTING.md). Please keep the project's rules: no game memory access, no injection, no automatic changes to game settings, no claims that results guarantee in-game performance.

Dependencies: [Raylib-cs](https://github.com/ChrisDill/Raylib-cs), [Microsoft.Data.Sqlite](https://www.nuget.org/packages/Microsoft.Data.Sqlite), xUnit.

## License

[MIT](LICENSE)
