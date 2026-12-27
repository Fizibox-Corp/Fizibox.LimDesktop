# Third-Party Notices

**Fizibox Lim Desktop** uses only publicly available open-source dependencies with commercially permissive licenses (no GPL, AGPL, or CC BY-NC components are bundled). Each component retains its original license:

## NuGet Packages (nuget.org)

| Package | License | Purpose |
| --- | --- | --- |
| `WPF-UI` | MIT | Fluent Windows 11 UI controls and theming |
| `CommunityToolkit.Mvvm` | MIT | MVVM source generators and observable commands |
| `Microsoft.Data.Sqlite` | MIT | Local SQLite storage for conversations, tasks, `.ics` cache, and FTS5 index |
| `SQLitePCLRaw.bundle_e_sqlite3` | Apache-2.0 (native SQLite: Public Domain) | Bundled native SQLite engine used by `Microsoft.Data.Sqlite` |
| `System.Security.Cryptography.ProtectedData` | MIT | Windows DPAPI encryption for local secrets and voiceprints |
| `System.Speech` | MIT | Optional Windows speech synthesis fallback |
| `NAudio` | MIT | Windows audio capture (WASAPI Loopback & WaveIn) and playback |
| `org.k2fsa.sherpa.onnx` | Apache-2.0 | Offline speech recognition (STT), VAD, speaker embedding, and TTS |
| `Microsoft.ML.OnnxRuntime` (bundled with `sherpa-onnx`) | MIT | Local ONNX model inference runtime |
| `xunit` / `Microsoft.NET.Test.Sdk` | Apache-2.0 / MIT | Automated unit testing (test projects only) |

## Bundled Fonts

| Font Family | License | Location |
| --- | --- | --- |
| `Oswald` | SIL Open Font License 1.1 | `src/Lim.Desktop.App/Assets/Fonts/Oswald-OFL.txt` |
| `Be Vietnam Pro` | SIL Open Font License 1.1 | `src/Lim.Desktop.App/Assets/Fonts/BeVietnamPro-OFL.txt` |

## Optional On-Demand Downloads (Not Bundled in Repository or Release Binary)

When explicitly initiated by the user inside the application:
- **Offline Speech Models** (`sherpa-onnx` VietASR, Silero VAD, 3D-Speaker, Supertonic): Apache-2.0 / MIT — downloaded on demand to `%LocalAppData%\LimDesktop\models\sherpa-voice\`.
- **`yt-dlp`** (for the optional Video/MP3 downloader): Unlicense (Public Domain) — downloaded on demand from official GitHub Releases with SHA-256 verification to `%LocalAppData%\LimDesktop\tools\`.
