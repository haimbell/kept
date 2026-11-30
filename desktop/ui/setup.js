// The server-address page (first launch, and "Change server…" in the tray). The app checks the address is a Kept
// server (GET /api/desktop/hello) before it saves it and opens Kept there; see connect_server in lib.rs.
const invoke = (cmd, args) => window.__TAURI_INTERNALS__.invoke(cmd, args)
const form = document.getElementById('form')
const input = document.getElementById('address')
const error = document.getElementById('error')
const button = document.getElementById('connect')

invoke('current_server').then((server) => {
  if (server && !input.value) input.value = server
})

form.addEventListener('submit', async (event) => {
  event.preventDefault()
  error.hidden = true
  button.disabled = true
  button.textContent = 'Checking…'
  try {
    await invoke('connect_server', { address: input.value })
  } catch (e) {
    error.textContent = String(e)
    error.hidden = false
    input.focus()
  } finally {
    button.disabled = false
    button.textContent = 'Connect'
  }
})
