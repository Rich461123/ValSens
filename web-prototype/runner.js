// 極簡測試框架：無外部依賴，瀏覽器直接執行。結果寫入 DOM 與 document.title（供 headless 讀取）。
const results = [];
let currentSuite = '';

export function describe(name, fn) {
  currentSuite = name;
  fn();
  currentSuite = '';
}

export function it(name, fn) {
  const full = `${currentSuite} › ${name}`;
  try {
    fn();
    results.push({ name: full, ok: true });
  } catch (e) {
    results.push({ name: full, ok: false, error: e && e.message ? e.message : String(e) });
  }
}

export function assertClose(actual, expected, tol = 1e-9, msg = '') {
  if (!(Math.abs(actual - expected) <= tol)) {
    throw new Error(`${msg} 預期 ${expected}（±${tol}），實際 ${actual}`);
  }
}
export function assertEqual(actual, expected, msg = '') {
  if (actual !== expected) throw new Error(`${msg} 預期 ${JSON.stringify(expected)}，實際 ${JSON.stringify(actual)}`);
}
export function assertTrue(cond, msg = '條件不成立') {
  if (!cond) throw new Error(msg);
}
export function assertThrows(fn, msg = '預期拋出例外') {
  let threw = false;
  try { fn(); } catch { threw = true; }
  if (!threw) throw new Error(msg);
}

export function report() {
  const passed = results.filter((r) => r.ok).length;
  const failed = results.length - passed;
  const out = document.getElementById('out');
  out.innerHTML = results
    .map((r) => `<div class="${r.ok ? 'ok' : 'fail'}">${r.ok ? '✔' : '✘'} ${r.name}${r.ok ? '' : ` — ${r.error}`}</div>`)
    .join('');
  const summary = `PASS ${passed} / FAIL ${failed}`;
  document.getElementById('summary').textContent = summary;
  document.title = summary;
  console.log(summary);
  results.filter((r) => !r.ok).forEach((r) => console.error(r.name, r.error));
}
