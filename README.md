# Fizibox Lim Desktop

**🇻🇳 Tiếng Việt** · [🇺🇸 English](./README.en.md)

[![Download for Windows](https://img.shields.io/badge/Download_for_Windows-Single--File_EXE-7E5394?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/releases/latest)
[![License: MPL-2.0](https://img.shields.io/badge/License-MPL--2.0-blue?style=for-the-badge)](./LICENSE)
[![Build & Test](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/actions/workflows/ci.yml/badge.svg)](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/actions/workflows/ci.yml)

**Fizibox Lim Desktop** là ứng dụng trợ lý AI đa phương tiện chạy trực tiếp trên Windows thuộc hệ sinh thái **Fizibox Luna** — được xây dựng bằng **.NET 10 (WPF + WPF-UI)** theo **Fizibox Design System v3.1/v3.2** và phát hành mã nguồn mở theo giấy phép **MPL-2.0**.

Ứng dụng được thiết kế để luôn đồng hành nhẹ nhàng ngay trên màn hình làm việc (qua linh vật nổi **Lim**), hỗ trợ giọng nói tiếng Việt offline, dịch nhanh tức thì, phụ đề họp song ngữ 2 kênh, việc cần làm & lịch `.ics`, tải video/MP3 sạch và tự động hoá thao tác máy tính an toàn dưới sự kiểm soát của người dùng.

---

## Fizibox Lim Desktop vs. Dịch vụ AI thuần đám mây

| Tiêu chí | Fizibox Lim Desktop (trên máy bạn) | Dịch vụ AI thuần đám mây |
| --- | --- | --- |
| **Lịch sử chat, việc làm, lịch & giọng nói** | Lưu cục bộ trên máy bạn (`%LocalAppData%\LimDesktop\`) | Lưu hoàn toàn trên máy chủ bên thứ ba |
| **Khoá API, token & giọng mẫu** | Mã hoá cục bộ bằng Windows DPAPI theo tài khoản Windows | Quản lý trên máy chủ ngoài |
| **Nơi AI chạy** | Bạn tự chọn: **Fizibox Luna**, nhà cung cấp bạn tin tưởng, hoặc **Ollama cục bộ** | Khoá cứng vào một nhà cung cấp |
| **Tương tác ngay tại chỗ** | Linh vật Lim nổi, nhấn đúp `Ctrl+C`, phụ đề họp 2 kênh, bấm `Esc × 2` dừng ngay | Phải mở trình duyệt, sao chép qua lại |
| **Kiểm soát rủi ro & doanh nghiệp** | Hỏi xác nhận, Windows Hello, Dry-run/Guide, nhật ký cục bộ & GPO | Khó kiểm soát ở mức máy trạm |
| **Minh bạch mã nguồn** | Mã nguồn mở **MPL-2.0**, ai cũng đọc và kiểm chứng được | Đóng kín |

---

## Về Fizibox và Fizibox Luna

**Fizibox** (Fizibox Corp) là công ty công nghệ Việt Nam xây dựng AI vận hành doanh nghiệp — *từ văn phòng đến hiện trường*:

- **Fizibox.OS & Fizibox Node** — AI thị giác chạy tại chỗ trên camera IP sẵn có của nhà máy, kho, cảng: phát hiện sớm nguy cơ cháy và mất an toàn, kiểm tra chất lượng trên dây chuyền, đọc biển số, mã container và đếm hàng ở cổng kho. Không cần thay camera hay đầu ghi, vẫn chạy khi mất Internet.
- **Fizibox Luna Copilot** — nền tảng AI điều hành doanh nghiệp: CRM B2B, báo giá và bóc tách vật tư, sản xuất & QC, kho, công việc, ticket hỗ trợ và tri thức nội bộ. Dùng thay Excel/Zalo/giấy tờ, hoặc chạy song song ERP sẵn có (SAP, Bravo, Odoo…) mà không làm bẩn dữ liệu lõi. Triển khai trên Cloud hoặc hoàn toàn tại chỗ (on-premise).

**Fizibox Lim Desktop** đưa Fizibox Luna xuống máy tính của từng nhân viên: hỏi đáp trên dữ liệu và quy trình của chính tổ chức, dịch và tóm tắt ngay tại chỗ đang làm việc, phụ đề cuộc họp — mà không phải mở trình duyệt.

### Vì sao bạn có thể yên tâm

- **Mã nguồn công khai** theo MPL-2.0 — ai cũng đọc và kiểm tra được ứng dụng làm gì trên máy mình.
- **Bạn chọn nơi AI chạy** — kết nối Fizibox Luna của tổ chức, dùng khoá API của nhà cung cấp bạn tin tưởng, hoặc chạy model hoàn toàn trên máy (Ollama / LM Studio). Không có máy chủ trung gian ẩn.
- **Dữ liệu nằm trên máy bạn** — hội thoại, cấu hình và model giọng nói lưu cục bộ; khoá API, token và giọng mẫu được mã hoá bằng Windows DPAPI theo tài khoản người dùng.
- **Con người luôn quyết định** — thao tác có rủi ro phải được bạn duyệt (hoặc xác thực Windows Hello), có nút dừng khẩn cấp, nhật ký kiểm toán cục bộ; các công cụ nhạy cảm tắt sẵn và quản trị viên có thể khoá cứng bằng GPO.
- **Báo lỗi bảo mật có kênh riêng** — xem [Chính sách bảo mật](./SECURITY.md).

Doanh nghiệp, đối tác tích hợp muốn triển khai Fizibox Luna hoặc Fizibox.OS: liên hệ qua [fizibox.com](https://fizibox.com).

---

## Tính năng chính

### 1. Kết nối AI linh hoạt (2 chế độ bình đẳng qua `IAiProvider`)
- **Fizibox Luna Copilot**: kết nối trực tiếp hệ thống Luna qua `/api/mobile/v1` (ghép nối bằng mã hoặc Email OTP, bảo vệ phiên bằng **DPoP RFC 9449**, chat streaming SSE, đính kèm tệp/ảnh, đồng bộ hội thoại và thông báo).
- **Tự kết nối model AI (BYOM)**: kết nối trực tiếp tới các nhà cung cấp phổ biến — **OpenAI-compatible**, **Anthropic**, **Google Gemini**, **Azure OpenAI**, hoặc chạy hoàn toàn cục bộ với **Ollama / LM Studio**.
- Hỗ trợ **Vision Multimodal** (gửi ảnh đính kèm hoặc ảnh chụp màn hình trực tiếp cho VLM), hiển thị phản hồi **RichText Markdown** (đậm/nghiêng, tiêu đề, danh sách, code block, link có ToolTip hiển thị URL đích), hiển thị khối suy luận (`reasoning_content` / thinking), tìm kiếm & xoá phiên chat, và mã hoá toàn bộ API key/token gắn theo origin bằng **Windows DPAPI** (`CurrentUser`).

### 2. Linh vật nổi Lim & Trải nghiệm năng suất cao
- Khởi động gọn nhẹ — mặc định chỉ hiện **Lim** trên desktop mà không bật cửa sổ chính che khuất công việc.
- **Vòng 6 nút thao tác nhanh quanh Lim**: **Phụ đề họp (`CC`)**, **Hỗ trợ nhanh (`A文`)**, **Việc & Lịch (`✓`)**, **Quay vùng màn hình**, **Micro nói trực tiếp (Push-to-Talk & Barge-In)** và nút **Ẩn Lim (`✕`)** — kèm hiệu ứng Hover (hiện nhãn chức năng ngay phía trên), Pressed và trạng thái Active rõ ràng.
- **Double `Ctrl+C` (Sao chép 2 lần)**: tự động mở bảng Hỗ trợ nhanh với văn bản điền sẵn (tự bỏ qua nội dung có cờ loại trừ của trình quản lý mật khẩu, không tự gửi lên AI khi chưa chọn tác vụ), hỗ trợ **RichText Markdown** và nút **Dán thay thế** quay thẳng lại cửa sổ đang làm việc.
- **Chụp & Quay vùng màn hình**: chọn vùng tự do để gửi thẳng vào AI phân tích hoặc lưu tệp cục bộ trong sandbox.

### 3. Giọng nói tiếng Việt Offline & Đọc phản hồi tự nhiên
- **Nhận diện giọng nói (STT) offline**: sử dụng `sherpa-onnx` (**VietASR Zipformer 68M int8**) kết hợp **Silero VAD** (có bộ đệm Pre-Roll 400ms chống mất chữ đầu câu) và phát hiện từ đánh thức khớp ranh giới từ (*"Lim ơi"* / *"Hey Lim"*).
- **Nhận diện giọng chủ nhân (Voiceprint)**: trích xuất vector đặc trưng 192 chiều bằng **3D-Speaker CampPlus**, lưu mã hoá DPAPI cục bộ và từ chối an toàn (fail-closed) khi bật chế độ chỉ nghe giọng chủ.
- **Giọng đọc (TTS) 2 tầng mượt mà**:
  - Gom nhịp câu liền mạch khi AI đang stream, tự loại bỏ Markdown, emoji, chữ CJK thừa, URL và đường dẫn Windows; tự đọc tự nhiên giờ `HH:mm`, `.ics` và viết tắt tiếng Việt.
  - Hỗ trợ **Supertonic 3 ONNX (44.1 kHz)** offline song ngữ Việt–Anh và tuỳ chọn endpoint TTS tương thích OpenAI (`/v1/audio/speech`) với khoá API TTS riêng gắn theo origin, tự động dự phòng sang offline khi mất mạng.

### 4. Phụ đề họp trực tiếp 2 kênh
- Ghi nhận đồng thời **âm thanh hệ thống (`WASAPI Loopback` → *Đối phương*)** và **micro (`WaveIn` → *Bạn*)** có cổng lọc tiếng vọng (**Acoustic Echo Gate**).
- Hiển thị trên **Overlay phụ đề nổi trong suốt** (`WS_EX_NOACTIVATE`) — luôn nổi trên Zoom, Microsoft Teams, Google Meet mà không cướp focus cửa sổ đang họp; tự động dừng thu âm ngay khi ẩn hoặc đóng.

### 5. Việc cần làm, Nhắc hẹn & Lịch họp (`.ics`)
- **To-Do & Nhắc hẹn cục bộ** (`productivity.db`): thêm nhanh bằng tay hoặc nói/chat với Lim (*"Lim ơi nhắc anh 3 giờ chiều gửi báo cáo"*), hỗ trợ hoãn `+10p`, và tự động nhắc qua bong bóng **Lim Mascot** + âm thanh/giọng nói.
- **Đồng bộ lịch `.ics` (chỉ đọc)**: dán link `.ics` (`https://…`) từ **Google Calendar**, **Outlook / Microsoft 365** hoặc nhập tệp `.ics` (hỗ trợ múi giờ `TZID`, sự kiện cả ngày, lịch lặp `RRULE`), tự nhắc trước giờ họp **5 phút** kèm nút mở nhanh **Phụ đề họp**.

### 6. Công cụ cục bộ & Tự động hoá màn hình (Computer Use)
- **Tự động hoá màn hình kiểu `openSkydive`**: nhóm công cụ `computer.*` (`computer.observe`, `computer.focus_window`, `computer.click`, `computer.type`, `computer.hotkey`, `computer.scroll`) sử dụng Windows **UI Automation** kết hợp Set-of-Marks và `SendInput` Unicode, chạy trong vòng lặp agentic đa bước.
- **Bảo mật theo nguyên tắc Permission & Sandbox First**:
  - 4 mức quyền: `Auto`, `Ask`, `Passkey` (xác thực **Windows Hello** từng lần), `Denied`. Các thao tác bấm chuột/gõ phím/phím tắt và mở URL đều yêu cầu hộp xác nhận hiển thị đầy đủ nội dung (có thanh cuộn).
  - **Path Sandbox** chặn truy cập ổ gốc, thư mục hệ thống, tên ngắn 8.3, ADS, UNC và kho chứng thực nhạy cảm; xác minh đường dẫn thực trên file handle (`GetFinalPathNameByHandleW`).
  - Các công cụ rủi ro (chạy lệnh/Python, quét mạng, kiểm tra Defender/Firewall, voiceprint) **tắt mặc định**, luôn có thanh báo trạng thái và nút **Dừng ngay**, ghi nhật ký kiểm toán JSONL cục bộ, và hỗ trợ quản trị viên khoá cứng qua **Registry / GPO** — xem [Hướng dẫn sử dụng](./USER_GUIDE.md#10-quyền-công-cụ-cục-bộ--an-toàn).

### 7. Cập nhật an toàn & Đơn thể (Single Instance)
- **Single-Instance Mutex**: mở lại ứng dụng sẽ tự đánh thức cửa sổ đang chạy thay vì tạo bản sao trùng lặp.
- **Delta Auto-Updater**: bắt buộc HTTPS, xác thực chữ ký số catalog **ECDSA P-256** với khoá công khai ghim sẵn, chống hạ cấp theo SemVer, kiểm tra mã băm SHA-256 và giải nén trên cùng handle khoá, chống junction/symlink (`ReparsePoint`) và kiểm tra ACL.

---

## Phím tắt toàn cục

| Phím tắt | Chức năng |
| --- | --- |
| `Ctrl + Alt + Q` | Mở bảng **Hỗ trợ nhanh** (dịch / tóm tắt / viết lại) |
| `Ctrl + Alt + S` | Chụp vùng màn hình và gửi phân tích nhanh |
| `Ctrl + Alt + M` | Bật / tắt **Overlay phụ đề họp** |
| Nhấn nhanh `Ctrl + C` 2 lần | Tự động bắt văn bản đang chọn và chạy **Hỗ trợ nhanh** |

---

## Yêu cầu hệ thống & Khởi chạy

### Yêu cầu
- **Hệ điều hành**: Windows 10 (1903+) hoặc Windows 11 (x64 / ARM64)
- **SDK**: [.NET 10 SDK](https://dotnet.microsoft.com/)
- **Gói phụ thuộc**: Chỉ dùng gói công khai từ `nuget.org` (không cần feed nội bộ).

### Build, Test & Run
```bash
git clone https://github.com/Fizibox-Corp/Fizibox.LimDesktop.git
cd Fizibox.LimDesktop

dotnet restore
dotnet build
dotnet test
dotnet run --project src/Lim.Desktop.App
```

### Cấu hình lần đầu
1. Khi ứng dụng khởi động, **Lim** sẽ xuất hiện ở góc màn hình (và biểu tượng dưới **System Tray**). Nhấn vào Lim hoặc biểu tượng khay hệ thống để mở cửa sổ chính.
2. Vào mục **Kết nối AI** ở cột điều hướng bên trái để ghép nối với **Fizibox Luna** hoặc nhập endpoint & API key model AI của bạn.
3. Vào mục **Giọng nói** để tải gói model tiếng Việt offline (`sherpa-onnx` VietASR + Silero VAD + Supertonic 3) chỉ với một lần nhấn.

---

## Cấu trúc mã nguồn (`Lim.Desktop.slnx`)

```text
Lim.Desktop/
├── src/
│   ├── Lim.Desktop.Core/        # Mô hình AI/Config, mã hoá DPAPI, SQLite (hội thoại, việc/lịch .ics) & Audit JSONL
│   ├── Lim.Desktop.Providers/   # IAiProvider cho Fizibox Luna (/api/mobile/v1 + DPoP) & BYOM (OpenAI/Anthropic/Gemini/Ollama)
│   ├── Lim.Desktop.Tools/       # Danh mục 31 công cụ cục bộ, Path Sandbox, Windows Hello, GPO & Computer Use
│   ├── Lim.Desktop.Voice/       # sherpa-onnx (VietASR, Silero VAD, 3D-Speaker, Supertonic 3), TTS & phụ đề 2 kênh
│   ├── Lim.Desktop.Updater/     # Delta update planner, ECDSA P-256 signature, SHA-256 & SafeDirectoryGuard
│   └── Lim.Desktop.App/         # Ứng dụng WPF + WPF-UI, MainWindow, FloatingMascotWindow, QuickAssist, RichText & Overlay
├── tests/
│   ├── Lim.Desktop.Core.Tests/
│   ├── Lim.Desktop.Providers.Tests/
│   └── Lim.Desktop.Updater.Tests/
└── USER_GUIDE.md
```

### Dữ liệu cục bộ trên máy người dùng
Toàn bộ cấu hình, lịch sử trò chuyện, việc cần làm, lịch `.ics`, khoá mã hoá và model giọng nói offline được lưu cục bộ tại `%LocalAppData%\LimDesktop\`:
- `settings.json` — cấu hình ứng dụng (không chứa API key dạng văn bản thuần)
- `secrets.dpapi` — khoá API, token, DPoP key và voiceprint đã mã hoá bằng Windows DPAPI
- `conversations.db` — cơ sở dữ liệu SQLite lưu hội thoại
- `productivity.db` — cơ sở dữ liệu SQLite lưu việc cần làm, nhắc hẹn và sự kiện lịch `.ics`
- `logs\*.jsonl` — nhật ký thực thi công cụ cục bộ
- `models\sherpa-voice\` — các model giọng nói offline tải về theo nhu cầu

---

## Tài liệu

- [Hướng dẫn sử dụng (User Guide)](./USER_GUIDE.md)
- [Chính sách bảo mật](./SECURITY.md)
- [Thông báo thành phần bên thứ ba (Third-Party Notices)](./THIRD_PARTY_NOTICES.md)
- [Hướng dẫn đóng góp & DCO](./CONTRIBUTING.md)
- [Chính sách nhãn hiệu (Trademarks)](./TRADEMARKS.md)

---

## Thành phần bên thứ ba (Third-Party Notices)

Dự án sử dụng các thư viện và tài nguyên mã nguồn mở công khai (mỗi thành phần giữ nguyên giấy phép gốc):
- [WPF-UI](https://github.com/lepoco/wpfui) (MIT)
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT)
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (Apache-2.0) cùng các mô hình nguồn mở VietASR, Silero VAD, 3D-Speaker, Supertonic
- [NAudio](https://github.com/naudio/NAudio) (MIT) & [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) (MIT)
- Phông chữ **Oswald** và **Be Vietnam Pro** (SIL Open Font License 1.1 — xem các tệp `*-OFL.txt` trong `src/Lim.Desktop.App/Assets/Fonts/`)

---

## Giấy phép

Mã nguồn phát hành theo [Mozilla Public License 2.0](./LICENSE) (MPL-2.0): bạn được dùng, sửa, phân phối và ghép **Fizibox Lim Desktop** với mã đóng; tệp nào của **Fizibox Lim Desktop** bạn sửa và phân phối thì phải công bố mã nguồn của tệp đó theo MPL-2.0. Thư viện bên thứ ba giữ giấy phép riêng của chúng.

Giấy phép mã nguồn **không** bao gồm quyền dùng nhãn hiệu. Các nhãn hiệu có tiền tố **Fizibox** (*Fizibox*, *Fizibox Lim*, *Fizibox Lim Desktop*, *Fizibox Luna*, *Fizibox Luna Copilot*, *Fizibox.OS*…) và logo thuộc Fizibox Corp — bản fork phân phối lại phải bỏ các nhãn hiệu này, đổi tên và logo, xem [Chính sách nhãn hiệu](./TRADEMARKS.md).