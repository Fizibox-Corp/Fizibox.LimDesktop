# Fizibox Lim Desktop

[🇻🇳 Tiếng Việt](./README.md) · **🇺🇸 English**

[![Download for Windows](https://img.shields.io/badge/Download_for_Windows-Single--File_EXE-7E5394?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/releases/latest)
[![License: MPL-2.0](https://img.shields.io/badge/License-MPL--2.0-blue?style=for-the-badge)](./LICENSE)
[![Build & Test](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/actions/workflows/ci.yml/badge.svg)](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/actions/workflows/ci.yml)

**Fizibox Lim Desktop** is an open-source Windows AI desktop companion built with **.NET 10 (WPF + WPF-UI)** under the **Mozilla Public License 2.0 (MPL-2.0)**. It lives quietly at the corner of your screen as **Fizibox Lim** with **33 local tools**, helping you search files & document contents in milliseconds, download video/audio for offline viewing, extract MP3 & `.srt` subtitles, share files over encrypted LAN between Lim desktops, translate & summarize on the spot, caption live meetings, manage tasks & `.ics` calendars, and safely automate repetitive desktop work — while keeping your data and control firmly in your hands.

<p align="center">
  <a href="./docs/media/en/showcase-carousel-en.mp4">
    <img src="./docs/media/en/showcase-carousel-en.webp" alt="Fizibox Lim Desktop Feature Showcase" width="100%" />
  </a>
  <br />
  <sub><em>Auto-playing 7-slide feature tour · <a href="./docs/media/en/showcase-carousel-en.mp4">Watch Full HD Video (MP4)</a></em></sub>
</p>

---

## Feature Gallery

| Fizibox Lim & 6 Pinned Shortcuts | Instant Document Search (FTS5 Worker) |
| :---: | :---: |
| ![Fizibox Lim](./docs/media/en/01-hero-lim.png) | ![Document Search](./docs/media/en/02-doc-search.png) |
| **Offline Video / MP3 & .srt Subtitles** | **Tasks, Reminders & .ics Calendar** |
| ![Media Downloader](./docs/media/en/03-media-downloader.png) | ![Tasks and Calendar](./docs/media/en/04-tasks-calendar.png) |
| **2-Channel Live Meeting Subtitles** | **Encrypted LAN File Share (TLS)** |
| ![Live Subtitles](./docs/media/en/05-voice-subtitles.png) | ![LAN File Share](./docs/media/en/07-lan-share.png) |

<p align="center">
  <img src="./docs/media/en/06-safety-control.png" alt="Safety Controls" width="75%" />
</p>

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

- **33 Built-In Local Tools & Customizable Fizibox Lim (up to 6 pinned shortcuts)**: one-click access to standalone tool windows (**Quick Assist**, **Live Meeting Subtitles**, **Tasks & `.ics` Calendar**, **Bulk Video/MP3 Downloader**, **Instant Document Search**, **Region Record**, **Push-to-Talk Mic**).
- **Instant Document Search (SQLite FTS5 + Dedicated Background Worker)**: searches file names and contents inside **PDF, Word, Excel, PowerPoint, and 40+ text/code formats** in milliseconds (diacritic-insensitive, including Vietnamese `đ` → `d`). Runs incremental batched indexing on a low-priority background thread with `FileSystemWatcher` realtime updates, and exposes the read-only `docs.search` tool to Lim AI.
- **Offline Video / Audio Downloader, MP3 & `.srt` Subtitles**: download video/audio for offline viewing, extract MP3, and generate offline `.srt` subtitles with concurrent per-host rate limiting, SQLite duplicate skipping, and HTTP Range Resume. *Only download content you have the right to use and comply with platform terms. Uses open-source `yt-dlp` (Unlicense), downloaded on first use from official releases with SHA-256 verification.*
- **Opt-In Encrypted LAN File Sharing (Windows Lim-to-Lim)**: disabled by default; uses TLS 1.2/1.3 with pinned certificate fingerprints on port **`53318` TCP/UDP** + multicast **`239.255.77.88`**, optional ≥ 6-char PIN with brute-force lockout, 15-minute idle auto-stop, per-session confirmation, SHA-256 verification, NTFS Mark-of-the-Web (`Zone.Identifier`), and isolated storage in `Downloads\Lim LAN`.
- **RichText Markdown & Double `Ctrl+C`**: copy twice anywhere to prefill translation/summarization/rewrite (automatically skips password-manager excluded clipboard formats) and paste back cleanly.
- **Offline Vietnamese Voice & 2-Channel Live Meeting Subtitles**: opt-in microphone (off on first startup), `Ctrl+Alt+Space` push-to-talk, offline STT/VAD/TTS (`sherpa-onnx`), and transparent `WS_EX_NOACTIVATE` captions separating system audio (*Other*) and mic (*You*).
- **Controlled Computer Use**: supports **Ask** (default), **Dry-run** (highlights target without clicking), **Guide** (visual pointers), and opt-in **Auto** (Windows Hello) — with global **`Esc × 2`** emergency stop and automatic pointer-yield when you move the mouse.
- **Local Tasks, Reminders & Read-Only `.ics` Calendar**: SQLite-backed To-Do & reminders plus read-only HTTPS `.ics` sync (Google Calendar / Outlook) with 5-minute meeting alerts.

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

## Supported AI Providers & Gateways

Open **Settings → AI Configuration** to connect **Fizibox Luna Copilot** or add any BYOM profile (all API keys are encrypted locally with Windows DPAPI and origin-bound):

| Category | Providers / Gateways | Kind | Example Endpoint |
| --- | --- | --- | --- |
| **Enterprise** | **Fizibox Luna Copilot** (Cloud or On-Premise) | Luna Mode | `https://<your-luna-server>` |
| **Multi-Model Gateways** | **OpenRouter**, **LiteLLM Proxy**, **One API / New API** | `OpenAiCompatible` | `https://openrouter.ai/api/v1` |
| **Vietnam AI Platforms** | **FPT AI Factory**, **VNG Cloud GreenNode**, **VNPT AI**, local OpenAI gateways | `OpenAiCompatible` | `https://mkp-api.fptcloud.com/v1` |
| **Global Providers** | **OpenAI**, **DeepSeek**, **Groq**, **xAI**, **Mistral**, **Together** | `OpenAiCompatible` | `https://api.openai.com/v1` |
| **Native APIs** | **Anthropic Claude**, **Google Gemini**, **Azure OpenAI / Foundry** | `Anthropic` / `Gemini` / `AzureOpenAi` | `https://api.anthropic.com/v1` · `https://generativelanguage.googleapis.com/v1beta` |
| **100% Local / Offline** | **Ollama**, **LM Studio**, **vLLM / llama.cpp** (no API key needed) | `Ollama` / `OpenAiCompatible` | `http://localhost:11434/v1` · `http://localhost:1234/v1` |

See the complete step-by-step table with example Model IDs in [USER_GUIDE.md](./USER_GUIDE.md#2-cấu-hình-kết-nối-ai-đầy-đủ-mọi-nhà-cung-cấp).

---

## Documentation & Licensing

- **Fizibox News & Service Notices Transparency**: when enabled (default), the app calls the public endpoint `GET https://luna.fizibox.com/house-ads?placement=lim-desktop&tier={free|pro}&lang={vi|en}` (adding `&tenant={slug}` only when signed in to Fizibox Luna) every 30 minutes to show a small sponsored **Tin Fizibox** card or service notices. It sends **no** tokens, emails, device IDs, DPoP proofs, or cookies. You can disable **Hiện Tin Fizibox** (stops all `kind=ad` network calls) or **Thông báo dịch vụ** anytime in **Settings**.
- [User Guide (Vietnamese)](./USER_GUIDE.md) · [Security Policy](./SECURITY.md) · [Third-Party Notices](./THIRD_PARTY_NOTICES.md) · [Contributing & DCO](./CONTRIBUTING.md) · [Trademarks](./TRADEMARKS.md)
- Source code is licensed under [MPL-2.0](./LICENSE). Official Fizibox trademarks and branding are governed by [TRADEMARKS.md](./TRADEMARKS.md), brand artwork/logos/icons by [Assets/LICENSE-ASSETS.md](./src/Lim.Desktop.App/Assets/LICENSE-ASSETS.md) (© Fizibox Corp, all rights reserved), and origin attribution by [NOTICE](./NOTICE).
