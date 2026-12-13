# Changelog

## 1.0.0 (2026-12-13)

The first stable version. Everything below is new since 0.1.0.

**Easier to set up**
- The installer can install the free **PawnIO** driver for CPU temperatures (ticked by default). It downloads the
  official release and checks its fingerprint before installing. The dashboard also has an **Install driver**
  button, and uninstalling PC Heat Monitor leaves PawnIO in place unless you choose to remove it.

**Easier to read**
- A new logo, and a friendly mascot, Kelvin, for the chat.
- **Simple** and **Detailed** views: Simple shows a few friendly cards and one sentence about what matters;
  Detailed shows every sensor and number.
- A **Details** pop-up for each part: the last hour's chart, temperatures, load, clocks, fans and limits (each
  marked "from the chip" or "typical value"), and every raw sensor under Advanced.

**New features**
- **"What's using your PC":** the programs using the most processor, graphics and memory right now, in plain words,
  grouped with everything they started.
- **Internet monitor:** an Internet card that says Good, Fair, Poor or Offline, with Wi-Fi signal, what you're using
  now and one sentence when something's wrong. One notification when the connection really drops, and one when it's
  back. It reads what Windows already knows plus a tiny ping to your own router.
- **"Ask about your PC":** a chat that answers questions like "why is my PC hot?", "is my Wi-Fi OK?" or "should I
  upgrade?" from this PC's own numbers, in English and Spanish. It works offline and understands follow-ups
  ("why?", "and the CPU?").
- **Optional smarter answers** (off by default): connect a free AI (Groq or Google Gemini, no card), a private one
  that runs on your PC (Ollama), or Anthropic's Claude (paid, your own key). You see exactly what will be sent
  before the first send, and nothing is sent until you press Send.
- **Crash and blue-screen answers:** ask "why did my PC crash?" and the assistant reads Windows' own log for the
  last 7 days and explains restarts, freezes and blue screens in plain words.

**Fixes and polish**
- The motherboard card shows the fan that's actually spinning.
- No "No reading" badge next to a temperature that has no limit.
- The headline says "warm" instead of "running cool" when a part is warm.
- Heat episodes show their real length.
- A calmer layout and many smaller fixes found while testing on real PCs.

## 0.1.0 (2026-12-03)

The first public version: tray temperature, alerts that don't nag, "who heated it up", tips with evidence, what
limits your game, history charts, English and Spanish.
