# AI providers

Kept plans with rules alone; AI is optional and bring-your-own-key. An admin adds providers under **Admin → AI and spend → Providers**: Anthropic, OpenAI, xAI Grok, Google Gemini, or any OpenAI-compatible endpoint (for example a local Ollama at `http://ollama:11434/v1`), and picks which features each one serves (intake triage, needs-reply check, recap, estimate hints, search embeddings, goal breakdown, push messages, speech). **Test key** lists the vendor's models and the one picked becomes that provider's default; Grok and Gemini are OpenAI-compatible endpoints filled in for you. Search embeddings need an embedding model, so they're off for a new provider until an admin turns them on with one.

- Every call is metered and shown on the AI spend screen by feature, person and model.
- Budgets: a monthly budget, an optional per-person budget, an alert at a chosen percentage, and what happens at 100% (alert only, a cheaper model, or pause non-essential features; planning and reply checks keep working).
- **Keep work text out of AI prompts** turns off AI for anything that would send work text; intake then falls back to its rules.
- With an embedding provider, search also matches by meaning; `POST /api/search/reindex` (admin) rebuilds the index.
