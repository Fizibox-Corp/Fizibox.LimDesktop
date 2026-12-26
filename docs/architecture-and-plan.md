# Lim Desktop — Kiến trúc & Kế hoạch Triển khai (Phase 1 → Phase 4)

> **Trạng thái**: Bản kế hoạch tổng thể v1.0 (đã đồng bộ quyết định với `luna-base` qua `luna.desktop` `#3184`, `#3185`, `#3189`).  
> **Giấy phép**: MPL-2.0 (nhãn hiệu có tiền tố `Fizibox` — `Fizibox Lim` / `Fizibox Luna` / `Fizibox.OS` — thuộc Fizibox Corp, xem `TRADEMARKS.md`).  
> **Nguyên tắc**: Clean-room 100%, public-ready từ ngày đầu, build hoàn toàn bằng gói công khai (`nuget.org` / `Luna.Sdk`).

---

## 1. Mục tiêu sản phẩm

**Lim Desktop** là trợ lý AI đa phương tiện trên Windows thuộc hệ sinh thái Luna, kết hợp đầy đủ năng lực tương tác máy tính cá nhân & phiên dịch họp trực tiếp, hoạt động linh hoạt theo **2 chế độ AI bình đẳng** (cùng mở mã nguồn chung, đứng sau một interface thống nhất `IAiProvider`):

1. **Mode A — Luna Copilot API (tái sử dụng `/api/mobile/v1`)**: kết nối trực tiếp tới hệ thống Luna Cloud của tổ chức (đăng nhập Email OTP hoặc ghép nối `POST /pair`, chat streaming SSE, upload tệp/ảnh, danh mục mô hình ASR, đồng bộ hội thoại & thông báo).
2. **Mode B — BYOM (Bring Your Own Model)**: người dùng tự kết nối tới model AI của riêng họ (**OpenAI-compatible**, **Anthropic Claude**, **Google Gemini**, **Azure OpenAI**, **Ollama / LM Studio local**), tự điều phối tool-calling cục bộ trên máy mà không phụ thuộc máy chủ Luna.

---

## 2. Tech Stack & Chuẩn giao diện

| Thành phần | Lựa chọn đã chốt | Ghi chú |
|---|---|---|
| Runtime & Ngôn ngữ | **.NET 10** (`net10.0-windows`), C# 14 | Nullable enabled, implicit usings |
| UI Framework | **WPF + WPF-UI (`4.3.x`) + CommunityToolkit.Mvvm** | Theo Fizibox Design System v3.1/v3.2 mục 5.2 (như `Luna.Memorial.Desktop`) |
| Design Tokens & Font | `Oswald` (heading) + `Be Vietnam Pro` (body) + `Cascadia Mono` (code) | Đóng gói kèm app (không tải CDN); màu tím chủ đạo `#7E5394`, nền `#F8FAFC` / dark `#0F1117`, compact UI: main text `14px`, line-height `20px`, table padding `6px`, page title `20px` |
| Web / Meeting Host | **Microsoft.Web.WebView2** | Chỉ dùng cho màn hình họp/phiên dịch web & preview nội dung khi cần |
| Speech / Audio | **NAudio** + **sherpa-onnx** (VietASR Zipformer 68M Apache-2.0 + VAD) | Tái sử dụng danh mục `/speech/models` của Luna hoặc tải model mở cục bộ |
| Lưu trữ cục bộ | **SQLite** (lịch sử chat BYOM, cache) + **DPAPI (`CurrentUser`)** (token/API key) + **JSONL** (audit log) | Không lưu bí mật dạng plaintext |
| Đặc quyền | **User-mode Tray App** ở MVP; tùy chọn **Windows Service + Named Pipe ACL** ở Phase 4 (Updater) | Giảm tối đa bề mặt tấn công |

---

## 3. Cấu trúc Solution & Modules

```text
Lim.Desktop/
├── Lim.Desktop.sln
├── README.md
├── LICENSE                          # MPL-2.0
├── TRADEMARKS.md                    # Chính sách nhãn hiệu (tiền tố Fizibox)
├── SECURITY.md
├── CONTRIBUTING.md                  # DCO + Clean-room rules
├── docs/
│   ├── architecture-and-plan.md     # Tài liệu này
│   └── risky-tools-policy.md        # Chính sách kiểm soát & GPO cho công cụ rủi ro
├── src/
│   ├── Lim.Desktop.Core/            # Domain models, IAiProvider, Permissions, Sandbox, AuditLog, DPAPI SecretStore
│   ├── Lim.Desktop.Providers/       # Mode A (LunaMobileV1Provider) + Mode B (OpenAI/Anthropic/Gemini/Ollama)
│   ├── Lim.Desktop.Tools/           # 21 công cụ cục bộ + Policy Engine + GPO Reader + Windows Hello Interop
│   ├── Lim.Desktop.Voice/           # Wake-word, sherpa-onnx offline ASR/VAD, TTS, Voiceprint (opt-in)
│   ├── Lim.Desktop.Updater/         # Safe Delta Updater (SHA-256, ReparsePoint/ACL guard) + tùy chọn Windows Service
│   └── Lim.Desktop.App/             # WPF + WPF-UI: MainWindow, TrayIcon, FloatingBubble, QuickTranslate, SubtitleOverlay
└── tests/
    ├── Lim.Desktop.Core.Tests/      # Unit tests: Sandbox, PermissionEngine, Policy/GPO, DPAPI, Provider serialization
    ├── Lim.Desktop.Providers.Tests/ # Contract tests cho /api/mobile/v1 SSE & BYOM adapters
    └── Lim.Desktop.Updater.Tests/   # Tests kiểm tra ReparsePoint/symlink, SHA-256, delta chain planning
```

---

## 4. Kiến trúc Hợp nhất Dual-AI (`IAiProvider`)

Để Mode A và Mode B cùng chia sẻ toàn bộ UI chat, streaming, đính kèm ảnh/tệp và vòng lặp gọi tool cục bộ:

```csharp
public interface IAiProvider
{
    string ProviderId { get; }           // "luna", "openai", "anthropic", "gemini", "ollama"
    AiProviderCapabilities Capabilities { get; } // Streaming, Vision, ToolCalling, CloudHistory, ServerPolicy
    IAsyncEnumerable<AiStreamEvent> StreamAsync(AiChatRequest request, CancellationToken ct);
    Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken ct);
    Task<AiHealthStatus> CheckHealthAsync(CancellationToken ct);
}
```

### Mode A — `LunaMobileV1Provider` (Hợp đồng `/api/mobile/v1`, OpenAPI v0.3.7)
- **Headers**: `X-Luna-App: lim-desktop/<version>`, `Accept-Language: vi|en`, `Authorization: Bearer <jwt>`.
- **Đăng nhập**:
  - Ghép nối nhanh cho desktop: `POST /pair` (nhập mã one-time 5 phút tạo từ web Luna).
  - Hoặc Email OTP: `POST /auth/{slug}/request-otp` → `POST /auth/{slug}/verify` (kèm `deviceId` GUID, `deviceName`, `platform: "windows"`, `appVersion`).
- **Quản lý phiên**: `TenantBearer` JWT (30 phút) + refresh token xoay vòng 30 ngày lưu bằng DPAPI (`CurrentUser`); xử lý `409 device_limit`, `426 app_update_required`, `401 token_reused`.
- **Chat & Tệp**: `POST /chat/stream` (SSE + heartbeat 15s, bắt buộc `Idempotency-Key`), `POST /uploads` → `attachmentIds`, quản lý hội thoại (`/conversations`, đổi tên/lưu trữ `PATCH /conversations/{id}`), đọc `/me`, `/notifications`, `/speech/models`.
- **Phụ thuộc phía server (`luna-base`)**: bổ sung `"windows"` vào `MobileSessionService.Platforms`.

### Mode B — `ByomProvider` (Adapter chuẩn cho model người dùng tự chọn)
- Hỗ trợ danh sách profile cấu hình: `OpenAI-Compatible` (OpenAI, DeepSeek, Groq, vLLM, LM Studio, Ollama `/v1`), `Anthropic Messages API`, `Google Gemini API`, `Azure OpenAI`.
- Vòng lặp **Local Agentic Tool Loop**: gửi schema các tool đang được bật → nhận `tool_calls` → đi qua `ToolPolicyEngine` (kiểm tra GPO → mức quyền → xác nhận người dùng / Windows Hello → Sandbox) → thực thi cục bộ → trả `tool_result` cho model.
- Lịch sử hội thoại BYOM lưu SQLite cục bộ (`%LocalAppData%\LimDesktop\byom.db`). Ghi rõ trong UI rằng phiên BYOM không áp dụng hạn mức/audit từ tenant Luna.

---

## 5. Mô hình Quyền, Sandbox & Bộ 21 Công cụ Cục bộ

Thứ tự kiểm tra bắt buộc cho **mọi** lời gọi tool:
1. **Hard-Deny List**: chặn vĩnh viễn `denied.arbitrary_bypass`, `denied.disable_av`, `denied.unlock_windows`.
2. **Enterprise Policy (Registry / GPO)**: đọc `HKLM\SOFTWARE\Policies\Fizibox\LimDesktop\Tools` (không thể ghi đè từ UI).
3. **Risky Tool Opt-in Gate**: 6 công cụ rủi ro tắt mặc định; bật phải qua Windows Hello + cảnh báo.
4. **4 Mức quyền**: `Auto` | `Ask` (hộp thoại xác nhận rõ tham số) | `Passkey` (Windows Hello mỗi lần hoặc phiên ngắn có dấu báo) | `Denied`.
5. **Path Sandbox**: chuẩn hoá đường dẫn + chặn symlink escape + chặn ổ đĩa gốc, `Windows`, `Program Files`, `UserProfile`, `.ssh`, `.aws`, `.gnupg`, `AppData\Roaming\Microsoft\Credentials|Protect|Crypto`.
6. **Active Indicator & Audit Log**: bật đèn báo trạng thái trên Tray/StatusBar + ghi JSONL cục bộ.

| Nhóm | Công cụ | Mặc định | Ghi chú an toàn |
|---|---|---|---|
| **Tệp (4)** | `file.read`, `file.write`, `file.delete`, `file.upload` | `Auto` / `Ask` / `Passkey` / `Auto` | `file.write` tự backup `.bak`; `file.delete` đưa vào Recycle Bin; bắt buộc qua Path Sandbox |
| **Lệnh (3)** | `shell.exec`, `shell.python`, `app.launch` | **Tắt** / **Tắt** / `Ask` | Timeout + kill entire process tree; thư mục làm việc cách ly |
| **Thiết bị & Nhập liệu (5)** | `device.screenshot`, `device.mic`, `device.camera`, `device.hand_gesture`, `input.keylog` | `Auto` / `Auto` / `Auto` / `Ask` / **Tắt** | `input.keylog` có giới hạn thời gian, tự dừng khi `SessionLock`, luôn hiện dấu báo |
| **Mạng & Hệ thống (4)** | `network.ports`, `network.scan`, `system.resources`, `system.kill_process` | `Auto` / **Tắt** / `Auto` / `Ask` | `network.scan` tắt mặc định, bật qua Windows Hello |
| **An ninh (2)** | `security.status`, `security.remediate` | `Auto` / **Tắt** | `security.remediate` chỉ bật lại bảo vệ / quét Defender, yêu cầu Passkey |
| **Cấm cứng (3)** | `denied.arbitrary_bypass`, `denied.disable_av`, `denied.unlock_windows` | `Denied` | Chặn cứng trong code |

---

## 6. Lộ trình Triển khai 4 Giai đoạn (Milestones)

### Phase 1 — Core Foundation, UI System & Dual AI Engine
- [ ] Khởi tạo `Lim.Desktop.sln` (`.NET 10`, `WPF + WPF-UI`), tích hợp `luna-tokens.json` thành WPF `ResourceDictionary` (Light/Dark) + đóng gói font `Oswald` & `Be Vietnam Pro` + cặp ngôn ngữ VI/EN.
- [ ] Xây dựng khung ứng dụng chuẩn Design System v3.1: Title bar + chuông thông báo + Sidebar hội thoại + Status bar hiển thị kết nối/mode/trạng thái + System Tray icon.
- [ ] Xây dựng `SecretStore` (DPAPI `CurrentUser`), `IAiProvider`, `LunaMobileV1Provider` (`POST /pair`, OTP, refresh token xoay vòng, `POST /chat/stream` SSE, `POST /uploads`, `/conversations`, `/me`).
- [ ] Xây dựng `ByomProvider` (OpenAI-compatible, Anthropic, Gemini, Ollama) + màn hình quản lý Model Profile + lưu hội thoại cục bộ SQLite.
- **Tiêu chí hoàn thành Phase 1**: Build & test xanh; đăng nhập Luna bằng mã Pair hoặc OTP (khi `luna-base` mở platform `windows`) và chat streaming thành công; đổi sang BYOM (OpenAI/Ollama) chat streaming thành công.

### Phase 2 — Security Engine, Sandbox & Local AI Tools
- [ ] Implement `ToolPolicyEngine`, `EnterpriseGpoReader`, `PathSandbox`, `LocalAuditLogger`, và `WindowsHelloVerifier` (`UserConsentVerifier` WinRT).
- [ ] Implement đầy đủ nhóm công cụ Tệp, Lệnh, Hệ thống, Mạng, An ninh và Thiết bị (màn hình/camera/micro), kết nối vào vòng lặp tool-calling cục bộ.
- [ ] Xây dựng UI *Công cụ & Bảo mật*: phân tầng quyền, cảnh báo bật công cụ rủi ro, dấu hiệu đang chạy (`Active Indicator`) + nút Kill Switch, trình xem nhật ký cục bộ.
- [ ] Giám sát `SessionLock`, trạng thái nguồn điện, thông báo Windows Toast.
- **Tiêu chí hoàn thành Phase 2**: Bộ unit test Sandbox (path traversal, symlink, thư mục cấm) & GPO override đạt 100%; xác nhận bật công cụ rủi ro bắt buộc qua Windows Hello và hiển thị dấu báo trực quan.

### Phase 3 — Desktop Productivity UX & Offline Voice
- [ ] **Floating Assistant Bubble**: cửa sổ WPF trong suốt 30 FPS, hoạt ảnh trạng thái/cảm xúc, hào quang, kéo thả bám cạnh, bảng thao tác nhanh, badge thông báo.
- [ ] **Quick Translate / Summarize / Analyze**: theo dõi clipboard tùy chọn + Global Hotkey, chụp vùng màn hình (`RegionCapture`), quay vùng màn hình (`RegionRecord`), gửi ảnh/chữ cho AI hiện tại (Luna hoặc BYOM), đọc to (TTS), thay thế nhanh vào cửa sổ nguồn.
- [ ] **Offline Voice**: tích hợp `NAudio` + `sherpa-onnx` (VietASR Zipformer 68M Apache-2.0 + VAD theo catalog `/speech/models` của Luna hoặc tự tải), wake-word tùy chỉnh, tùy chọn voiceprint cục bộ (opt-in, tắt mặc định).
- [ ] Điều khiển cử chỉ hai bàn tay qua camera (opt-in).
- **Tiêu chí hoàn thành Phase 3**: Phím tắt dịch/chụp vùng hoạt động mượt dưới 200ms mở popup; nhận giọng nói tiếng Việt offline chạy ổn định không cần cloud.

### Phase 4 — Live Meeting Subtitle Overlay, Safe Auto-Updater & Packaging
- [ ] **Live Meeting & Bilingual Subtitle Overlay**: cửa sổ họp/phiên dịch (WebView2 + fallback offline) và lớp phụ đề nổi trong suốt (`WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE`) hiển thị song ngữ (lời dịch + lời gốc), chỉnh cỡ chữ/độ mờ nền/kéo thả không cướp focus Zoom/Teams/Meet.
- [ ] **Safe Delta Auto-Updater**: hỗ trợ `catalog-v2`, kiểm tra SHA-256, chống junction/symlink (`ReparsePoint`) & kiểm tra ACL không kế thừa, hỗ trợ thanh thông báo cập nhật trong app; tùy chọn Windows Service + Named Pipe ACL cho máy triển khai doanh nghiệp.
- [ ] Đóng gói bộ cài MSIX / MSI + script CI build sạch từ `nuget.org` (không cần feed nội bộ).
- [ ] (Tùy chọn sau khi chốt với `luna-base`): nâng cấp xác thực thiết bị DPoP (`ES256`) và endpoint đồng bộ policy/audit phía server.

---

## 7. Phối hợp với `luna-base`

- Kênh trao đổi chính thức: **`luna.desktop`** (`luna-desktop` ↔ `luna-base`).
- Yêu cầu đang mở phía server:
  1. Thêm `"windows"` vào `MobileSessionService.Platforms` cho `/api/mobile/v1`.
  2. (Phase 2/4 nếu cần): thiết kế endpoint đồng bộ policy công cụ & audit log từ phía tổ chức.
