// Runs in the Kept window before each page loads (see lib.rs). It tells the web app it is inside the desktop app
// (web/src/lib/desktop.ts reads window.keptDesktop) and pairs the app as one of the signed-in person's devices, so the
// app can show Kept's notifications natively. Values in __DOUBLE_UNDERSCORES__ are filled in by lib.rs.
(function () {
  if (window.keptDesktop) return
  var SERVER = __SERVER__
  var LABEL = __LABEL__
  var settle
  var info = { version: __VERSION__, platform: __PLATFORM__, ready: new Promise(function (r) { settle = r }) }
  window.keptDesktop = info
  if (location.origin !== SERVER) {
    settle({ endpoint: null })
    return
  }

  function invoke(cmd, args) {
    return window.__TAURI_INTERNALS__.invoke(cmd, args || {})
  }

  async function me() {
    var res = await fetch('/api/me', { credentials: 'same-origin' })
    return res.ok ? (await res.json()).id : null
  }

  // Paired for the person signed in here: keep it. Someone else (or the server dropped the device): pair again,
  // handing in the old token so that device goes. Not signed in: try again later.
  async function pair() {
    var state = await invoke('desktop_state')
    var who = await me()
    if (!who) return null
    if (state.paired && state.userId === who) return state.endpoint
    var res = await fetch('/api/desktop/devices', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ label: LABEL, replaces: state.replaces || null }),
    })
    if (!res.ok) return null
    var d = await res.json()
    await invoke('desktop_paired', { id: d.id, userId: d.userId, endpoint: d.endpoint, token: d.token })
    return d.endpoint
  }

  var timer = null
  async function run() {
    var endpoint = null
    try {
      endpoint = await pair()
    } catch (e) {
      endpoint = null
    }
    settle({ endpoint: endpoint })
    if (endpoint) {
      info.ready = Promise.resolve({ endpoint: endpoint })
      if (timer) clearInterval(timer)
      timer = null
    } else if (!timer) {
      // Not signed in yet: the sign-in page is part of the single-page app, so check again now and then.
      timer = setInterval(attempt, 15000)
    }
    return endpoint
  }

  // One pairing at a time, however often it is asked for.
  var inflight = null
  function attempt() {
    if (!inflight) inflight = run().finally(function () { inflight = null })
    return inflight
  }

  // lib.rs calls this when the server stopped knowing the device (removed in My settings); the web app's blocker
  // calls it while it waits for the app to pair (web/src/lib/desktop.ts).
  window.__keptDesktopPair = attempt
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', attempt)
  else attempt()
})()
