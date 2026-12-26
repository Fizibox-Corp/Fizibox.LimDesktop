# Fizibox Lim Desktop

**Fizibox Lim Desktop** là ứng dụng trợ lý AI đa phương tiện chạy trực tiếp trên Windows thuộc hệ sinh thái **Fizibox Luna** — được xây dựng bằng **.NET 10 (WPF + WPF-UI)** theo **Fizibox Design System v3.1/v3.2** và phát hành mã nguồn mở theo giấy phép **MPL-2.0**.

Ứng dụng được thiết kế để luôn đồng hành nhẹ nhàng ngay trên màn hình làm việc (qua linh vật nổi **Lim**), hỗ trợ giọng nói tiếng Việt offline, dịch nhanh tức thì, phụ đề họp song ngữ 2 kênh và tự động hoá thao tác máy tính an toàn dưới sự kiểm soát của người dùng.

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
- **Fizibox Luna Copilot**: kết nối trực tiếp hệ thống Luna qua `/api/mobile/v1` (ghép nối bằng mã hoặc Email OTP, chat streaming SSE, đính kèm tệp/ảnh, đồng bộ hội thoại và thông báo).
- **Tự kết nối model AI (BYOM)**: kết nối trực tiếp tới các nhà cung cấp phổ biến — **OpenAI-compatible**, **Anthropic**, **Google Gemini**, **Azure OpenAI**, hoặc chạy hoàn toàn cục bộ với **Ollama / LM Studio**.
- Hỗ trợ **Vision Multimodal** (gửi ảnh đính kèm hoặc ảnh chụp màn hình trực tiếp cho VLM), hiển thị khối suy luận (`reasoning_content` / thinking), tìm kiếm & xoá phiên chat, và mã hoá toàn bộ API key/token bằng **Windows DPAPI** (`CurrentUser`).

### 2. Linh vật nổi Lim & Trải nghiệm năng suất cao
- Khởi động gọn nhẹ — mặc định chỉ hiện **Lim** trên desktop mà không bật cửa sổ chính che khuất công việc.
- **Vòng nút thao tác nhanh quanh Lim**: mở nhanh **Phụ đề họp (`CC`)**, **Hỗ trợ nhanh (`A文`)**, **Quay vùng màn hình**, và nút **Nói chuyện trực tiếp (Push-to-Talk)** có hỗ trợ ngắt lời tức thì (**Barge-In**).
- **Double `Ctrl+C` (Sao chép 2 lần)**: tự động bật bảng Hỗ trợ nhanh để dịch/tóm tắt/viết lại đoạn văn bản đang chọn, kèm nút **Dán thay thế** quay thẳng lại cửa sổ đang làm việc.
- **Chụp & Quay vùng màn hình**: chọn vùng tự do để gửi thẳng vào AI phân tích hoặc lưu tệp cục bộ trong sandbox.

### 3. Giọng nói tiếng Việt Offline & Đọc phản hồi mượt mà
- **Nhận diện giọng nói (STT) offline**: sử dụng `sherpa-onnx` (**VietASR Zipformer 68M int8**) kết hợp **Silero VAD** (có bộ đệm Pre-Roll 400ms chống mất chữ đầu câu) và phát hiện từ đánh thức (*"Lim ơi"* / *"Hey Lim"*).
- **Nhận diện giọng chủ nhân (Voiceprint)**: trích xuất vector đặc trưng 192 chiều bằng **3D-Speaker CampPlus** và lưu mã hoá DPAPI cục bộ.
- **Giọng đọc (TTS) 2 tầng chống giật**:
  - Đọc phản hồi theo từng câu khi AI đang stream, tự động loại bỏ ký tự Markdown, emoji, URL và đường dẫn Windows trước khi đọc.
  - Hỗ trợ **Supertonic 3 ONNX (44.1 kHz)** offline song ngữ Việt–Anh và tuỳ chọn endpoint TTS tương thích OpenAI (`/v1/audio/speech`), tự động dự phòng sang offline khi mất mạng.

### 4. Phụ đề họp trực tiếp 2 kênh
- Ghi nhận đồng thời **âm thanh hệ thống (`WASAPI Loopback` → *Đối phương*)** và **micro (`WaveIn` → *Bạn*)** có cổng lọc tiếng vọng (**Acoustic Echo Gate**).
- Hiển thị trên **Overlay phụ đề nổi trong suốt** (`WS_EX_NOACTIVATE`) — luôn nổi trên Zoom, Microsoft Teams, Google Meet mà không cướp focus cửa sổ đang họp.

### 5. Công cụ cục bộ & Tự động hoá màn hình (Computer Use)
- **Tự động hoá màn hình kiểu `openSkydive`**: nhóm công cụ `computer.*` (`computer.observe`, `computer.focus_window`, `computer.click`, `computer.type`, `computer.hotkey`, `computer.scroll`) sử dụng Windows **UI Automation** kết hợp Set-of-Marks và `SendInput` Unicode, chạy trong vòng lặp agentic đa bước.
- **Bảo mật theo nguyên tắc Permission & Sandbox First**:
  - 4 mức quyền: `Auto`, `Ask`, `Passkey` (xác thực **Windows Hello**), `Denied`.
  - **Path Sandbox** chặn truy cập thư mục hệ thống và kho chứng thực nhạy cảm.
  - Các công cụ rủi ro (chạy lệnh/Python, quét mạng, kiểm tra Defender/Firewall, voiceprint) **tắt mặc định**, luôn có thanh báo trạng thái khi đang chạy, ghi nhật ký kiểm toán JSONL cục bộ, và hỗ trợ quản trị viên khoá cứng qua **Registry / GPO** — xem [Hướng dẫn sử dụng](./USER_GUIDE.md#9-quyền-công-cụ-cục-bộ--an-toàn).

### 6. Cập nhật an toàn & Đơn thể (Single Instance)
- **Single-Instance Mutex**: mở lại ứng dụng sẽ tự đánh thức cửa sổ đang chạy thay vì tạo bản sao trùng lặp.
- **Delta Auto-Updater**: kiểm tra mã băm SHA-256, chặn junction/symlink (`ReparsePoint`) và kiểm tra quyền thư mục ACL trước khi áp dụng bản cập nhật.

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
│   ├── Lim.Desktop.Core/        # Mô hình AI/Config, mã hoá DPAPI, lưu trữ SQLite & Audit JSONL
│   ├── Lim.Desktop.Providers/   # IAiProvider cho Fizibox Luna (/api/mobile/v1) & BYOM (OpenAI/Anthropic/Gemini/Ollama)
│   ├── Lim.Desktop.Tools/       # Danh mục 27 công cụ cục bộ, Path Sandbox, Windows Hello, GPO & Computer Use
│   ├── Lim.Desktop.Voice/       # sherpa-onnx (VietASR, Silero VAD, 3D-Speaker, Supertonic 3), TTS & phụ đề 2 kênh
│   ├── Lim.Desktop.Updater/     # Delta update planner, SHA-256 & SafeDirectoryGuard (chống ReparsePoint/ACL)
│   └── Lim.Desktop.App/         # Ứng dụng WPF + WPF-UI, MainWindow, FloatingMascotWindow, QuickAssist & Overlay
├── tests/
│   ├── Lim.Desktop.Core.Tests/
│   ├── Lim.Desktop.Providers.Tests/
│   └── Lim.Desktop.Updater.Tests/
└── USER_GUIDE.md
```

### Dữ liệu cục bộ trên máy người dùng
Toàn bộ cấu hình, lịch sử trò chuyện, khoá mã hoá và model giọng nói offline được lưu cục bộ tại `%LocalAppData%\LimDesktop\`:
- `settings.json` — cấu hình ứng dụng (không chứa API key dạng văn bản thuần)
- `secrets.dpapi` — khoá API, token và voiceprint đã mã hoá bằng Windows DPAPI
- `conversations.db` — cơ sở dữ liệu SQLite lưu hội thoại
- `audit\*.jsonl` — nhật ký thực thi công cụ cục bộ
- `models\sherpa-voice\` — các model giọng nói offline tải về theo nhu cầu

---

## Tài liệu

- [Hướng dẫn sử dụng (User Guide)](./USER_GUIDE.md)
- [Chính sách bảo mật](./SECURITY.md)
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