# Where this machine's Kept is and its token: KEPT_URL / KEPT_TOKEN_FILE, else ~/.config/kept/url and ~/.config/kept/agent-token.
kept_token_file="${KEPT_TOKEN_FILE:-$HOME/.config/kept/agent-token}"
kept_url="${KEPT_URL:-$(cat "$HOME/.config/kept/url" 2>/dev/null)}"
kept_url="${kept_url%/}"
kept_ready() { [ -r "$kept_token_file" ] && [ -n "$kept_url" ]; }
