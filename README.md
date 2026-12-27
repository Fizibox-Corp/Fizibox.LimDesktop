# Fizibox Lim Desktop

**🇻🇳 Tiếng Việt** · [🇺🇸 English](./README.en.md)

[![Download for Windows](https://img.shields.io/badge/Download_for_Windows-Single--File_EXE-7E5394?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/releases/latest)
[![License: MPL-2.0](https://img.shields.io/badge/License-MPL--2.0-blue?style=for-the-badge)](./LICENSE)
[![Build & Test](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/actions/workflows/ci.yml/badge.svg)](https://github.com/Fizibox-Corp/Fizibox.LimDesktop/actions/workflows/ci.yml)

**Fizibox Lim Desktop** là ứng dụng trợ lý AI đa phương tiện chạy trực tiếp trên Windows thuộc hệ sinh thái **Fizibox Luna** — được xây dựng bằng **.NET 10 (WPF + WPF-UI)** theo **Fizibox Design System v3.1/v3.2** và phát hành mã nguồn mở theo giấy phép **MPL-2.0**.

Ứng dụng đồng hành nhẹ nhàng ngay góc màn hình làm việc (qua **Fizibox Lim**) với **33 công cụ cục bộ** sẵn sàng hỗ trợ mỗi ngày: tìm tài liệu siêu tốc theo cả tên tệp lẫn nội dung bên trong (PDF, Word, Excel, PowerPoint), tải video/âm thanh để xem offline, tách MP3 & tạo phụ đề `.srt`, chia sẻ tệp LAN mã hoá giữa các máy Lim, phụ đề họp trực tiếp 2 kênh, giọng nói tiếng Việt offline, việc cần làm & lịch `.ics`, và tự động hóa thao tác màn hình an toàn dưới sự kiểm soát hoàn toàn của bạn.

<p align="center">
  <a href="./docs/media/showcase-carousel.mp4">
    <img src="./docs/media/showcase-carousel.webp" alt="Fizibox Lim Desktop — Trình chiếu tính năng" width="100%" />
  </a>
  <br />
  <sub><em>Trình chiếu tự động 7 nhóm tính năng nổi bật · <a href="./docs/media/showcase-carousel.mp4">Xem bản Video HD (MP4)</a></em></sub>
</p>

---

## Khám phá nhanh qua hình ảnh

| Fizibox Lim & 6 nút tắt tùy chỉnh | Tìm tài liệu siêu tốc (Worker nền) |
| :---: | :---: |
| ![Fizibox Lim](./docs/media/01-hero-lim.png) | ![Tìm tài liệu siêu tốc](./docs/media/02-doc-search.png) |
| **Tải Video / MP3 xem offline & Phụ đề .srt** | **Việc cần làm, Nhắc hẹn & Lịch họp .ics** |
| ![Media Downloader](./docs/media/03-media-downloader.png) | ![Việc và Lịch](./docs/media/04-tasks-calendar.png) |
| **Phụ đề họp 2 kênh & Giọng nói Offline** | **Chia sẻ tệp LAN mã hóa (TLS)** |
| ![Phụ đề họp trực tiếp](./docs/media/05-voice-subtitles.png) | ![Chia sẻ tệp LAN](./docs/media/07-lan-share.png) |

<p align="center">
  <img src="./docs/media/06-safety-control.png" alt="Kiểm soát và An toàn" width="75%" />
</p>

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

### 2. Linh vật nổi Lim & 33 công cụ tích hợp (Ghim tối đa 6 nút tắt yêu thích)
- Khởi động gọn nhẹ — mặc định chỉ hiện **Lim** ở góc desktop (kèm nút riêng ở thanh trái để hiện/ẩn lại Lim bất kỳ lúc nào), không bật cửa sổ lớn che khuất công việc.
- **Tùy chỉnh tối đa 6 nút tắt nhanh quanh Lim**: tự do chọn công cụ hay dùng nhất trong số **Phụ đề họp (`CC`)**, **Hỗ trợ nhanh (`A文`)**, **Việc & Lịch (`✓`)**, **Media / Video / MP3 (`▶`)**, **Tìm tài liệu (`🔍`)**, **Quay vùng (`●`)**, **Micro nói trực tiếp**, và **Ẩn Lim (`✕`)** — mỗi công cụ mở một cửa sổ độc lập gọi tức thì từ Lim.
- **Double `Ctrl+C` (Sao chép 2 lần)**: tự động mở bảng Hỗ trợ nhanh với văn bản điền sẵn (tự bỏ qua nội dung có cờ loại trừ của trình quản lý mật khẩu, không tự gửi lên AI khi chưa chọn tác vụ), hỗ trợ **RichText Markdown** và nút **Dán thay thế** quay thẳng lại cửa sổ đang làm việc.
- **Chụp & Quay vùng màn hình**: chọn vùng tự do để gửi thẳng vào AI phân tích hoặc lưu tệp cục bộ trong sandbox.

### 3. Tìm tài liệu siêu tốc (SQLite FTS5 + Background Worker riêng)
- **Tìm tức thì cả tên tệp lẫn nội dung bên trong**: hỗ trợ **PDF, Word (`.docx`), Excel (`.xlsx`), PowerPoint (`.pptx`)** và hơn 40 định dạng văn bản/mã nguồn — gõ tiếng Việt **có dấu hoặc không dấu** (kể cả `đ` → `d`) đều ra kết quả trong vài mili-giây kèm đoạn trích nổi bật.
- **Worker nền chuyên biệt (`BelowNormal`)**: quét tăng dần và gom lô trên SQLite chế độ WAL để xử lý hàng chục nghìn tệp mà không làm lag giao diện; tự cập nhật realtime khi có tệp mới/sửa/xóa và có nút **Dừng** quét tức thì.
- **Hỏi Lim trực tiếp**: bấm **Hỏi Lim** ngay trên kết quả tìm được để đẩy nội dung vào khung Chat, hoặc nhờ Lim tự tìm tài liệu giúp bạn qua công cụ cục bộ `docs.search`.

### 4. Tải video/âm thanh xem offline, tách MP3, tạo phụ đề `.srt` & Chia sẻ tệp LAN
- **Tải video/âm thanh xem offline & tách MP3**: dán một hoặc nhiều liên kết để tải hàng loạt (tối đa 3 luồng, khóa 1 luồng/domain), chống tải trùng SQLite, hỗ trợ nối tiếp HTTP Range Resume và tạo phụ đề `.srt` tiếng Việt offline. *Chỉ tải nội dung bạn có quyền sử dụng; tuân thủ điều khoản của nền tảng. Lim dùng công cụ mã mở `yt-dlp` (Unlicense), tải từ trang phát hành chính thức (kiểm SHA-256) khi bạn dùng lần đầu.*
- **Chia sẻ tệp LAN giữa các máy Windows chạy Fizibox Lim (tắt mặc định)**: truyền tệp trực tiếp qua **HTTPS (TLS 1.2/1.3)** ghim vân tay chứng chỉ, cổng **`53318` TCP/UDP** + multicast **`239.255.77.88`** (cho IT doanh nghiệp), hỗ trợ mã PIN ≥ 6 ký tự chống dò, tự tắt sau 15 phút không hoạt động, xác nhận từng phiên, kiểm SHA-256, gắn Mark-of-the-Web (`Zone.Identifier`) và lưu riêng tại `Downloads\Lim LAN` (ngoài `workspace`).

### 5. Giọng nói tiếng Việt Offline & Phụ đề họp trực tiếp 2 kênh
- **Micro tắt mặc định khi khởi động lần đầu** để bạn hoàn toàn chủ động. Hỗ trợ **nhấn giữ / gọi nhanh (`Ctrl+Alt+Space`)**, nhận diện giọng nói tiếng Việt offline (`sherpa-onnx` VietASR + Silero VAD), nhận diện giọng chủ nhân (**3D-Speaker**, mã hóa DPAPI) và đọc phản hồi mượt mà.
- **Overlay phụ đề họp 2 kênh trong suốt** (`WS_EX_NOACTIVATE`): tách riêng *Đối phương* (âm thanh hệ thống) và *Bạn* (micro có lọc tiếng vọng), nổi gọn trên Zoom/Teams/Meet mà không cướp chuột/phím và tự dừng thu âm ngay khi ẩn.

### 6. Việc cần làm, Nhắc hẹn & Lịch họp (`.ics`)
- **Cửa sổ Việc & Lịch trực quan**: thanh tổng quan KPI, lịch tháng rộng rãi, nút chọn nhanh giờ nhắc (`+15p`, `+1h`, `17:00`, `9:00 ngày mai`), hoãn `+10p`, và tự nhắc qua bong bóng **Lim** + giọng nói.
- **Đồng bộ lịch `.ics` (chỉ đọc)**: dán link `.ics` (`https://…`) từ **Google Calendar**, **Outlook / Microsoft 365** hoặc nhập tệp `.ics`, tự nhắc trước giờ họp **5 phút** kèm nút mở nhanh **Phụ đề họp**.

### 7. Điều khiển màn hình an toàn (Computer Use) & Minh bạch dữ liệu
- **4 chế độ kiểm soát rõ ràng**: **Hỏi từng bước (mặc định)** · **Chạy thử không bấm (`Dry-run`)** · **Chỉ tay hướng dẫn (`Guide`)** · **Tự động hoàn toàn (`Auto`, cần xác thực Windows Hello)**.
- **Dừng khẩn cấp mọi lúc bằng `Esc × 2`**: nhấn phím `Esc` 2 lần ở bất kỳ đâu để dừng ngay mọi thao tác đang chạy; khi bạn di chuyển chuột, Lim tự nhường quyền điều khiển.
- **Minh bạch từ lần gửi đầu tiên**: hiển thị rõ dữ liệu nào đi đâu và dữ liệu nào ở lại trên máy trước khi gửi; **Path Sandbox**, nhật ký kiểm toán cục bộ và khóa cứng **Registry / GPO** cho doanh nghiệp — xem [Hướng dẫn sử dụng](./USER_GUIDE.md#12-quyền-công-cụ-cục-bộ-danh-mục-33-công-cụ--an-toàn).

### 8. Cập nhật an toàn & Đơn thể (Single Instance)
- **Single-Instance Mutex**: mở lại ứng dụng sẽ tự đánh thức cửa sổ đang chạy thay vì tạo bản sao trùng lặp.
- **Delta Auto-Updater**: bắt buộc HTTPS, xác thực chữ ký số catalog **ECDSA P-256** với khoá công khai ghim sẵn, chống hạ cấp theo SemVer, kiểm tra mã băm SHA-256 và giải nén an toàn.

---

## Phím tắt toàn cục

| Phím tắt | Chức năng |
| --- | --- |
| `Ctrl + Alt + Q` | Mở bảng **Hỗ trợ nhanh** (dịch / tóm tắt / viết lại) |
| `Ctrl + Alt + S` | Chụp vùng màn hình và gửi phân tích nhanh |
| `Ctrl + Alt + M` | Bật / tắt **Overlay phụ đề họp** |
| `Ctrl + Alt + Space` | Bấm nói lệnh trực tiếp với Lim (**Push-to-Talk**) |
| Nhấn nhanh `Ctrl + C` 2 lần | Tự động bắt văn bản đang chọn và chạy **Hỗ trợ nhanh** |
| Nhấn nhanh `Esc` 2 lần | **Dừng khẩn cấp** mọi thao tác tự động & phản hồi đang chạy |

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

### Cấu hình kết nối AI lần đầu
1. Khi ứng dụng khởi động, **Lim** sẽ xuất hiện ở góc màn hình (và biểu tượng dưới **System Tray**). Nhấn vào Lim hoặc biểu tượng khay hệ thống để mở cửa sổ chính.
2. Vào mục **Cài đặt → Cấu hình AI** để chọn **Fizibox Luna Copilot** hoặc tự kết nối bất kỳ nhà cung cấp/gateway/model cục bộ nào:

| Nhóm | Nhà cung cấp / Gateway tiêu biểu | Loại (`Kind`) | Endpoint mẫu |
| --- | --- | --- | --- |
| **Doanh nghiệp** | **Fizibox Luna Copilot** | Chế độ Luna | `https://<may-chu-luna-cua-ban>` |
| **Gateway đa model** | **OpenRouter**, **LiteLLM**, **One API / New API** | `OpenAiCompatible` | `https://openrouter.ai/api/v1` |
| **AI tại Việt Nam** | **FPT AI Factory**, **VNG Cloud GreenNode**, **VNPT AI / 9Router…** | `OpenAiCompatible` | `https://mkp-api.fptcloud.com/v1` |
| **Quốc tế** | **OpenAI**, **DeepSeek**, **Groq**, **xAI**, **Mistral** | `OpenAiCompatible` | `https://api.openai.com/v1` |
| **Quốc tế (riêng)** | **Anthropic Claude**, **Google Gemini**, **Azure OpenAI** | `Anthropic` / `Gemini` / `AzureOpenAi` | `https://api.anthropic.com/v1` · `https://generativelanguage.googleapis.com/v1beta` |
| **Offline trên máy** | **Ollama**, **LM Studio**, **vLLM** (không cần API Key) | `Ollama` / `OpenAiCompatible` | `http://localhost:11434/v1` · `http://localhost:1234/v1` |

> Xem bảng hướng dẫn chi tiết từng nhà cung cấp, ví dụ Model ID và lưu ý bảo mật tại [Hướng dẫn cấu hình kết nối AI](./USER_GUIDE.md#2-cấu-hình-kết-nối-ai-đầy-đủ-mọi-nhà-cung-cấp).

3. Vào mục **Cài đặt → Giọng nói** để tải gói model tiếng Việt offline (`sherpa-onnx` VietASR + Silero VAD + Supertonic 3) chỉ với một lần nhấn.

---

## Cấu trúc mã nguồn (`Lim.Desktop.slnx`)

```text
Lim.Desktop/
├── src/
│   ├── Lim.Desktop.Core/        # Mô hình AI/Config, mã hoá DPAPI, SQLite (hội thoại, việc/lịch .ics, chỉ mục FTS5) & Audit JSONL
│   ├── Lim.Desktop.Providers/   # IAiProvider cho Fizibox Luna (/api/mobile/v1 + DPoP) & BYOM (OpenAI/Anthropic/Gemini/Ollama)
│   ├── Lim.Desktop.Tools/       # Danh mục 33 công cụ cục bộ, Path Sandbox, Windows Hello, GPO, Media & Computer Use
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
- `document-index.db` — chỉ mục tìm kiếm tài liệu SQLite FTS5 (chạy trên Worker nền riêng)
- `downloads-archive.db` — lịch sử tải media giúp chống tải trùng tự động
- `logs\*.jsonl` — nhật ký thực thi công cụ cục bộ
- `models\sherpa-voice\` — các model giọng nói offline tải về theo nhu cầu

### Minh bạch về «Tin Fizibox» & Thông báo dịch vụ
- Khi bật (mặc định), ứng dụng gọi endpoint công khai `GET https://luna.fizibox.com/house-ads?placement=lim-desktop&tier={free|pro}&lang={vi|en}` (chỉ kèm `&tenant={slug}` nếu bạn đang đăng nhập Fizibox Luna) mỗi 30 phút để hiển thị thẻ nhỏ **Tin Fizibox** (gắn nhãn *Tài trợ · Fizibox*) hoặc **Thông báo dịch vụ**.
- **Không gửi** token, email, mã máy, DPoP hay cookie. Bạn có thể tắt **«Hiện Tin Fizibox»** (không gọi mạng cho quảng cáo) hoặc tắt hẳn **«Thông báo dịch vụ»** ngay trong mục **Cài đặt**.

---

## Tài liệu

- [Hướng dẫn sử dụng (User Guide)](./USER_GUIDE.md)
- [Chính sách bảo mật](./SECURITY.md)
- [Thông báo thành phần bên thứ ba (Third-Party Notices)](./THIRD_PARTY_NOTICES.md)
- [Giấy phép tài sản thương hiệu (Logo / Icon / Lim)](./src/Lim.Desktop.App/Assets/LICENSE-ASSETS.md) — © Fizibox Corp, all rights reserved, sử dụng theo [TRADEMARKS.md](./TRADEMARKS.md)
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