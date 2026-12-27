# Fizibox Lim Desktop

[🇻🇳 Tiếng Việt](./README.md) · **🇺🇸 English**

[![Download for Windows](https://img.shields.io/badge/Download_for_Windows-Single--File_EXE-7E5394?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/releases/latest)
[![License: MPL-2.0](https://img.shields.io/badge/License-MPL--2.0-blue?style=for-the-badge)](./LICENSE)
[![Build & Test](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/actions/workflows/ci.yml/badge.svg)](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/actions/workflows/ci.yml)

**Fizibox Lim Desktop** is an open-source Windows AI desktop companion built with **.NET 10 (WPF + WPF-UI)** under the **Mozilla Public License 2.0 (MPL-2.0)**. It lives quietly at the corner of your screen via the floating **Lim** mascot, helping you translate, summarize, caption live meetings, manage daily tasks & `.ics` calendars, download clean videos/MP3s, and safely automate repetitive desktop work — while keeping your data and control firmly in your hands.

---

## About Fizibox & Fizibox Luna

**Fizibox** (Fizibox Corp) builds operational AI for enterprises — *from the office to the field*:
- **Fizibox.OS & Fizibox Node**: on-premise visual AI running directly on existing IP cameras in factories, warehouses, and ports (safety & fire early detection, quality inspection, license plate & container reading, gate counting) — works even without Internet.
- **Fizibox Luna Copilot**: enterprise operations AI covering B2B CRM, quoting, production & QC, inventory, tasks, support tickets, and internal knowledge — deployable on Cloud or fully on-premise.
- **Fizibox Lim Desktop**: brings Fizibox Luna — or your own AI provider / local Ollama model — directly to every employee's Windows desktop without switching to a browser.

### Why You Can Trust It

| Aspect | Fizibox Lim Desktop | Cloud-Only AI Tools |
| --- | --- | --- |
| **Chats, tasks, calendars & voice** | Stored locally on your Windows PC (`%LocalAppData%\LimDesktop\`) | Stored on third-party servers |
| **API keys, tokens & voiceprints** | Encrypted locally with Windows DPAPI (`CurrentUser`) | Hosted remotely |
| **AI backend choice** | You choose: **Fizibox Luna**, your own API provider, or **local Ollama** | Locked to one vendor |
| **Human-in-the-loop safety** | Explicit confirmation, Windows Hello, Dry-run/Guide, `Esc × 2` stop, GPO | Limited endpoint governance |
| **Transparency** | Open-source **MPL-2.0** — inspect every line | Closed source |

---

## Key Capabilities

- **Floating Lim Mascot with Customizable Shortcuts (up to 6)**: one-click access to standalone tool windows (**Quick Assist**, **Live Meeting Subtitles**, **Tasks & `.ics` Calendar**, **Video/MP3 Downloader**, **Region Record**, **Push-to-Talk Mic**).
- **RichText Markdown & Double `Ctrl+C`**: copy twice anywhere to prefill translation/summarization/rewrite (automatically skips password-manager excluded clipboard formats) and paste back cleanly.
- **Offline Vietnamese Voice & 2-Channel Live Meeting Subtitles**: opt-in microphone (off on first startup), offline STT/VAD/TTS (`sherpa-onnx`), and transparent `WS_EX_NOACTIVATE` captions separating system audio (*Other*) and mic (*You*).
- **Controlled Computer Use**: supports **Ask** (default), **Dry-run** (highlights target without clicking), **Guide** (visual pointers), and opt-in **Auto** (Windows Hello) — with global **`Esc × 2`** emergency stop and automatic pointer-yield when you move the mouse.
- **Local Tasks, Reminders & Read-Only `.ics` Calendar**: SQLite-backed To-Do & reminders plus read-only HTTPS `.ics` sync (Google Calendar / Outlook) with 5-minute meeting alerts.
- **Clean Video / MP3 Downloader & `.srt` Subtitles**: on-demand official `yt-dlp` (SHA-256 verified) + offline `.srt` subtitle generation.

---

## Quickstart

Download the standalone single-file `.exe` from [GitHub Releases](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/releases/latest) and run it directly — no runtime install required.

Or build from source (Windows 10/11 + [.NET 10 SDK](https://dotnet.microsoft.com/)):

```bash
git clone https://github.com/Fizibox-Corp/Fizibox.LimDesktop.git
cd Fizibox.LimDesktop
dotnet restore
dotnet build
dotnet test
dotnet run --project src/Lim.Desktop.App
```

---

## Documentation & Licensing

- [User Guide (Vietnamese)](./USER_GUIDE.md) · [Security Policy](./SECURITY.md) · [Third-Party Notices](./THIRD_PARTY_NOTICES.md) · [Contributing & DCO](./CONTRIBUTING.md) · [Trademarks](./TRADEMARKS.md)
- Source code is licensed under [MPL-2.0](./LICENSE). Official Fizibox trademarks and branding are governed by [TRADEMARKS.md](./TRADEMARKS.md) and origin attribution by [NOTICE](./NOTICE).
