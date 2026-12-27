# Hướng dẫn sử dụng Fizibox Lim Desktop

Tài liệu này hướng dẫn cách cài đặt, thiết lập và sử dụng **Fizibox Lim Desktop** hằng ngày trên Windows 10/11.

---

## 1. Cài đặt & Khởi động lần đầu

1. Tải bản phát hành mới nhất hoặc tự build từ mã nguồn:
   ```bash
   dotnet run --project src/Lim.Desktop.App
   ```
2. Khi khởi động, **Lim** sẽ xuất hiện nhẹ nhàng ở góc màn hình (và biểu tượng dưới **System Tray** ở góc phải thanh tác vụ) mà không tự bật cửa sổ lớn che khuất công việc của bạn.
3. Nhấn vào **Lim** (hoặc biểu tượng dưới khay hệ thống) để mở cửa sổ chính **Fizibox Lim Desktop**.

---

## 2. Cấu hình kết nối AI (Đầy đủ mọi nhà cung cấp)

Vào mục **Cài đặt → Cấu hình AI** ở cột điều hướng bên trái. Bạn có thể chuyển đổi linh hoạt giữa **Fizibox Luna Copilot** và bất kỳ nhà cung cấp / gateway / model cục bộ nào dưới đây (có thể lưu nhiều hồ sơ cùng lúc để đổi nhanh).

### Cách A — Kết nối Fizibox Luna Copilot (Dành cho doanh nghiệp / tổ chức)
- **Địa chỉ máy chủ Luna**: `https://<ten-may-chu-luna-cua-ban>` (Cloud hoặc On-Premise nội bộ).
- **Mã tổ chức (Tenant)**: mã tổ chức do quản trị viên Luna cung cấp.
- **Đăng nhập**: chọn **Ghép nối bằng mã** (từ cổng quản trị Luna) hoặc **Email OTP**. Phiên được bảo vệ tự động bằng **DPoP** và mã hoá cục bộ theo tài khoản Windows của bạn.

---

### Cách B — Tự kết nối model AI (BYOM)

> **Lưu ý về định dạng Endpoint**: bạn chỉ cần nhập địa chỉ gốc (thường kết thúc bằng `/v1` với chuẩn OpenAI/Anthropic, hoặc gốc domain với Azure OpenAI) — Lim sẽ tự động nối phần đường dẫn còn lại (`/chat/completions`, `/messages`, …).

#### 1. Gateway đa model (1 API Key dùng hàng trăm model)

| Nhà cung cấp / Gateway | Loại kết nối (`Kind`) | Endpoint | Ví dụ Model ID | Ghi chú |
| --- | --- | --- | --- | --- |
| **OpenRouter** | `OpenAiCompatible` | `https://openrouter.ai/api/v1` | `openai/gpt-4o-mini`, `anthropic/claude-sonnet-4`, `google/gemini-2.5-flash`, `deepseek/deepseek-chat-v3` | Hỗ trợ gọi công cụ (Tool Calling) & Vision với đa số model lớn; lấy key tại `openrouter.ai/keys`. |
| **LiteLLM Proxy** | `OpenAiCompatible` | `https://<domain-cua-ban>/v1` | Tên alias model cấu hình trên LiteLLM | Phù hợp công ty muốn quản lý quota & kiểm soát chi phí tập trung. |
| **One API / New API** | `OpenAiCompatible` | `https://<domain-cua-ban>/v1` | Theo danh sách model trên gateway | Tương thích đầy đủ chuẩn OpenAI Chat Completions + Streaming. |

#### 2. Nhà cung cấp & nền tảng AI tại Việt Nam

| Nhà cung cấp | Loại kết nối (`Kind`) | Endpoint | Ví dụ Model ID | Ghi chú |
| --- | --- | --- | --- | --- |
| **FPT AI Factory / FPT Cloud AI Marketplace** | `OpenAiCompatible` | `https://mkp-api.fptcloud.com/v1` | `Llama-3.3-70B-Instruct`, `DeepSeek-R1`, `Qwen2.5-72B-Instruct`, `FPT.AI-Code` | Hạ tầng GPU tại Việt Nam, độ trễ thấp; lấy API Key tại `ai.fptcloud.com`. |
| **VNG Cloud (GreenNode AI)** | `OpenAiCompatible` | `https://<endpoint-greennode-cua-ban>/v1` | Theo model triển khai trên GreenNode AI Portal | Dán Serverless / Dedicated Endpoint chuẩn OpenAI từ bảng điều khiển GreenNode. |
| **VNPT AI / Viettel AI / Gateway VN (9Router…)** | `OpenAiCompatible` | `https://<endpoint-nha-cung-cap>/v1` | Theo mã model nhà cung cấp cấp | Mọi nền tảng/gateway tại Việt Nam hỗ trợ chuẩn OpenAI `/v1/chat/completions` đều cắm chạy trực tiếp. |

#### 3. Nhà cung cấp quốc tế phổ biến

| Nhà cung cấp | Loại kết nối (`Kind`) | Endpoint | Ví dụ Model ID | Ghi chú |
| --- | --- | --- | --- | --- |
| **OpenAI** | `OpenAiCompatible` | `https://api.openai.com/v1` | `gpt-4o-mini`, `gpt-4.1`, `gpt-4o` | Hỗ trợ đầy đủ Vision & 33 công cụ cục bộ. |
| **Anthropic (Claude)** | `Anthropic` | `https://api.anthropic.com/v1` | `claude-sonnet-4-20250514`, `claude-3-5-haiku-latest` | Lim tự nối `/messages` và gửi header `x-api-key`. |
| **Google Gemini** | `Gemini` | `https://generativelanguage.googleapis.com/v1beta` | `gemini-2.5-flash`, `gemini-2.5-pro` | Lấy API Key miễn phí/trả phí tại Google AI Studio; hỗ trợ ảnh/Vision rất nhanh. |
| **Azure OpenAI / Microsoft Foundry** | `AzureOpenAi` | `https://<ten-resource>.openai.azure.com` | Tên **Deployment** (ví dụ `gpt-4o-mini`) | Điền thêm `API Version` (ví dụ `2024-10-21`); Lim tự ghép URL deployment. |
| **DeepSeek** | `OpenAiCompatible` | `https://api.deepseek.com/v1` | `deepseek-chat`, `deepseek-reasoner` | Hiển thị rõ khung suy luận (Thinking) khi dùng `deepseek-reasoner`. |
| **Groq** | `OpenAiCompatible` | `https://api.groq.com/openai/v1` | `llama-3.3-70b-versatile`, `qwen-qwq-32b` | Tốc độ phản hồi cực nhanh, rất hợp cho **Hỗ trợ nhanh** & dịch tức thì. |
| **xAI (Grok)** | `OpenAiCompatible` | `https://api.x.ai/v1` | `grok-3-mini`, `grok-3` | Hỗ trợ chuẩn OpenAI + suy luận. |
| **Mistral / Together / Fireworks** | `OpenAiCompatible` | `https://api.mistral.ai/v1` (hoặc `/v1` tương ứng) | `mistral-large-latest`, `Qwen/Qwen2.5-72B-Instruct-Turbo` | Dùng chung chuẩn `OpenAiCompatible`. |

#### 4. Chạy 100% trên máy của bạn (Offline, miễn phí, không gửi dữ liệu ra ngoài)

| Phần mềm cục bộ | Loại kết nối (`Kind`) | Endpoint | Ví dụ Model ID | API Key |
| --- | --- | --- | --- | --- |
| **Ollama** | `Ollama` (hoặc `OpenAiCompatible`) | `http://localhost:11434/v1` | `qwen2.5:7b`, `gemma3:4b`, `llama3.2` | Để trống |
| **LM Studio** | `OpenAiCompatible` | `http://localhost:1234/v1` | Tên model đang bật Local Server | Để trống |
| **vLLM / llama.cpp server** | `OpenAiCompatible` | `http://localhost:8000/v1` | Tên model đang phục vụ | Để trống (hoặc key nội bộ) |

---

### Mẹo tối ưu & Lưu ý bảo mật khi cấu hình
- **Lưu & Kiểm tra kết nối**: sau khi điền thông tin, bấm **Lưu & Kiểm tra** — Lim sẽ gửi một yêu cầu nhỏ xác nhận endpoint, model và API Key hoạt động ổn định.
- **Model nhanh tùy chọn**: trong mục **Công cụ**, bạn có thể nhập thêm một model nhẹ/nhanh (ví dụ `gpt-4o-mini`, `gemini-2.5-flash` hoặc `llama-3.3-70b-versatile`) chuyên phục vụ **Hỗ trợ nhanh** và **Phụ đề họp**, giúp phản hồi tức thì mà tiết kiệm chi phí.
- **Khoá API gắn chặt theo domain (`Origin`)**: toàn bộ API Key được mã hoá bằng **Windows DPAPI** theo tài khoản Windows của bạn và gắn chặt với đúng tên miền bạn đã nhập. Nếu bạn sửa Endpoint sang một tên miền khác, Lim sẽ yêu cầu nhập lại API Key 1 lần để tránh rò rỉ khoá sang máy chủ ngoài ý muốn.
- **Giọng đọc TTS qua API (tuỳ chọn)**: ngoài giọng đọc tiếng Việt offline có sẵn, trong **Cài đặt → Giọng nói** bạn có thể trỏ tới bất kỳ endpoint tương thích OpenAI `/v1/audio/speech` nào (và khi mất mạng, Lim tự chuyển mượt về giọng đọc offline).

---

## 3. Fizibox Lim & Tùy chỉnh vòng nút tắt nhanh (tối đa 6 nút)

Quanh **Lim** hiển thị vòng nút thao tác nhanh (tối đa **6 nút** để màn hình luôn gọn đẹp) với phản hồi rõ ràng: khi di chuột qua, nút phóng nhẹ và hiện **nhãn tên chức năng** ngay phía trên; khi nhấn, nút nhún xác nhận; khi tính năng đang bật, nút đổi màu nổi bật.

Bạn có thể vào **Công cụ** để bật/tắt tùy ý **tối đa 6 trong 8 nút** sau:
- **CC** — Mở/đóng **Overlay phụ đề họp** song ngữ 2 kênh (sáng nền tím khi đang mở).
- **A文** — Mở cửa sổ **Hỗ trợ nhanh** (dịch, tóm tắt, viết lại).
- **✓** — Mở cửa sổ **Việc cần làm, Nhắc hẹn & Lịch họp (`.ics`)**.
- **▶** — Mở cửa sổ **Tải Video / MP3 hàng loạt & Tạo phụ đề `.srt`**.
- **🔍** — Mở cửa sổ **Tìm tài liệu siêu tốc** (tìm theo tên & nội dung PDF, Word, Excel, PowerPoint, Text).
- **● (Đỏ)** — **Quay vùng màn hình** để gửi cho Lim phân tích.
- **Micro** — Nhấn để nói chuyện ngay với Lim (đổi xanh lá khi đang nghe); nếu Lim đang đọc phản hồi, nhấn nút này sẽ ngắt lời ngay để nghe bạn (**Barge-In**).
- **✕ (Góc trên-phải)** — Ẩn nhanh Lim (có thể bấm nút riêng ở thanh trái cửa sổ chính hoặc biểu tượng dưới **System Tray** để hiện lại bất cứ lúc nào).

Bạn có thể kéo thả Lim đến bất kỳ vị trí nào trên màn hình, hoặc bấm trực tiếp vào Lim để mở cửa sổ chính.

---

## 4. Trò chuyện, Đính kèm tệp/ảnh & Quản lý phiên chat

- Câu trả lời của Lim được định dạng **RichText Markdown** (in đậm, in nghiêng, tiêu đề, danh sách thụt lề, khung mã nguồn, liên kết `http(s)` có ToolTip hiển thị URL đích thật trước khi bấm) và hỗ trợ bôi đen sao chép.
- Nhấn nút **đính kèm** ở ô soạn tin để gửi tệp văn bản/mã nguồn hoặc hình ảnh (hỗ trợ các model Vision).
- Sử dụng ô **Tìm kiếm** ở cột lịch sử để lọc nhanh hội thoại cũ (hỗ trợ gõ không dấu tiếng Việt).
- Nhấn biểu tượng **Thùng rác** trên từng phiên chat (hoặc nút xoá trên thanh tiêu đề) để xoá phiên không còn cần thiết.
- Nhấn **Dừng** bất cứ lúc nào để ngắt câu trả lời hoặc tác vụ đang chạy.

---

## 5. Giọng nói tiếng Việt offline & Đọc phản hồi

1. Vào mục **Giọng nói** ở cột bên trái và nhấn **Tải mô hình giọng nói** để cài đặt bộ nhận diện & giọng đọc tiếng Việt chạy trực tiếp trên máy (không cần mạng).
2. **Gọi Lim bằng giọng nói**: nói **"Lim ơi"** (khớp ranh giới từ, có thể tuỳ chỉnh cụm từ đánh thức) rồi nói tiếp yêu cầu của bạn.
3. **Bảo vệ bằng giọng chủ (Voiceprint)**: nếu muốn chỉ giọng nói của bạn mới kích hoạt được Lim, bật **Chỉ nghe giọng chủ** và làm theo hướng dẫn ghi mẫu giọng ngắn. Mẫu giọng được mã hoá cục bộ bằng Windows DPAPI; nếu thiếu mô hình nhận diện hoặc đoạn nói quá ngắn, hệ thống tự động từ chối an toàn.
4. **Đọc phản hồi tự nhiên**: khi bạn hỏi bằng giọng nói, Lim tự gom nhịp câu mượt mà, bỏ ký tự định dạng Markdown, emoji, chữ ngoại lai thừa, đường dẫn và đọc tự nhiên các mốc giờ (`14:11` → *"14 giờ 11"*), `.ics`, viết tắt tiếng Việt. Bạn cũng có thể nhập khoá API dịch vụ TTS riêng (gắn theo đúng máy chủ TTS) ngay trong tab **Giọng nói**.

---

## 6. Phụ đề họp trực tiếp 2 kênh

- Nhấn nút **CC** quanh Lim hoặc bấm `Ctrl + Alt + M` để mở khung phụ đề nổi trong suốt.
- Khung phụ đề luôn nằm trên Zoom, Microsoft Teams, Google Meet mà **không cướp tiêu điểm chuột/bàn phím**.
- Nhấn **▶ Nghe họp (Máy + Mic)** để tách riêng hai kênh:
  - **Đối phương**: lấy trực tiếp từ âm thanh hệ thống.
  - **Bạn**: lấy từ micro (có bộ lọc chống vọng loa).
- Chọn ngôn ngữ dịch mong muốn trên thanh công cụ phụ đề. Khi ẩn bằng `Ctrl + Alt + M` hoặc đóng khung, ứng dụng tự động dừng thu âm ngay lập tức.

---

## 7. Hỗ trợ nhanh, Chụp vùng & Quay vùng màn hình

- **Sao chép 2 lần (Double `Ctrl + C`)**: bôi đen đoạn văn bản ở bất kỳ ứng dụng nào rồi bấm nhanh `Ctrl + C` hai lần — bảng **Hỗ trợ nhanh** sẽ mở ra với đoạn văn bản đã điền sẵn để bạn chọn **Dịch**, **Tóm tắt**, **Viết lại** hoặc **Giải thích**, sau đó bấm **Dán thay thế** để đưa kết quả về đúng cửa sổ cũ.
  - *Riêng tư*: nội dung từ trình quản lý mật khẩu (có cờ loại trừ clipboard) được tự động bỏ qua và ứng dụng không bao giờ tự gửi clipboard lên AI khi bạn chưa bấm chọn tác vụ.
- **Chụp vùng (`Ctrl + Alt + S`)**: kéo chọn vùng bất kỳ trên màn hình để đưa thẳng vào Hỗ trợ nhanh hoặc cuộc trò chuyện.

---

## 8. Việc cần làm, Nhắc hẹn & Lịch họp (`.ics`)

Mở cửa sổ **Việc & Lịch** từ mục **Công cụ** hoặc bấm nút **`✓`** quanh Lim (hay ra lệnh trực tiếp bằng chat/giọng nói):
- **Thêm việc & đặt nhắc hẹn**: nhập tiêu đề cùng giờ nhắc nhanh (`+15p`, `+1h`, `17:00`, `9:00 ngày mai`, `27/12 14:00`), hoặc nói *"Lim ơi nhắc anh 30 phút nữa gửi báo cáo"*. Đến giờ, **Lim** sẽ tự hiện bong bóng nhắc kèm nút **Hoãn +10p** / đánh dấu hoàn thành.
- **Đồng bộ lịch `.ics` (chỉ đọc)**: dán liên kết `.ics` (`https://…`) từ **Google Calendar**, **Outlook / Microsoft 365** hoặc bấm **Nhập tệp `.ics`** để xem lịch tháng rộng rãi và danh sách cuộc họp, tự động nhắc trước giờ họp **5 phút** kèm nút mở nhanh **Phụ đề họp**.

---

## 9. Tìm tài liệu siêu tốc (SQLite FTS5 + Worker nền)

- Mở từ nút **Tìm tài liệu** trong mục **Công cụ** (hoặc bật làm nút tắt `🔍` quanh **Lim**).
- Thêm các thư mục công việc cần theo dõi (mặc định gồm `Workspace` và `Documents`). **Worker nền** chạy riêng ở mức ưu tiên thấp, tự bỏ qua các thư mục rác (`node_modules`, `.git`, `bin`, `obj`…) và tự cập nhật realtime khi có tệp mới/sửa/xóa.
- Gõ từ khóa tiếng Việt **có dấu hoặc không dấu** (kể cả `đ` → `d`) để tìm cả tên tệp lẫn nội dung bên trong **PDF, Word, Excel, PowerPoint, Text** — bấm **Mở**, **Mở thư mục**, hoặc **Hỏi Lim** để đưa thẳng nội dung vào khung Chat (hoặc nhờ Lim tự tìm qua công cụ `docs.search`).

---

## 10. Tải video/âm thanh xem offline, tách MP3, phụ đề `.srt` & Chia sẻ tệp LAN

- Mở cửa sổ **Tải Video/MP3** từ mục **Công cụ** hoặc nút `▶` quanh **Lim** để tải video/âm thanh xem offline, tách MP3 hoặc tạo phụ đề `.srt` tiếng Việt hoàn toàn offline.
- Hỗ trợ dán nhiều liên kết (tải song song tối đa 3 link, 1 luồng/domain), chống tải trùng, nối tiếp khi rớt mạng (HTTP Range Resume) và tự chia thư mục con.
- **Lưu ý sử dụng**: *Chỉ tải nội dung bạn có quyền sử dụng; tuân thủ điều khoản của nền tảng. Lim dùng công cụ mã mở `yt-dlp`, tải từ trang phát hành chính thức (kiểm SHA-256) khi bạn dùng lần đầu.*

### Chia sẻ tệp LAN giữa các máy Windows chạy Fizibox Lim
- Mở cửa sổ **Chia sẻ LAN** từ mục **Công cụ** (tắt mặc định khi khởi động app — tự tắt sau 15 phút không hoạt động).
- **Thông số mạng cho IT doanh nghiệp**: cổng **`53318` TCP/UDP**, nhóm multicast **`239.255.77.88`** (có thể nhập IP thủ công nếu mạng chặn multicast).
- Dữ liệu mã hóa **HTTPS (TLS 1.2/1.3)** ghim vân tay chứng chỉ, hỗ trợ **Mã PIN ≥ 6 ký tự** (khóa IP sau 5 lần sai/10 phút, tự tắt sau 20 lần sai toàn cục), chỉ hiện 1 hộp thoại xác nhận tại 1 thời điểm (ghi rõ tên tự khai, IP, vân tay rút gọn và cảnh báo tệp thực thi/macro), tự kiểm **SHA-256**, gắn cờ **Mark-of-the-Web (`Zone.Identifier`)** và lưu riêng ngoài workspace tại **`Downloads\Lim LAN`**.

---

## 11. Tự động hoá màn hình bằng AI (Computer Use)

**Fizibox Lim Desktop** có thể quan sát giao diện các cửa sổ đang mở trên Windows và thực hiện chuỗi thao tác giúp bạn (như mở ứng dụng, chuyển cửa sổ, bấm nút, gõ văn bản tiếng Việt/Anh, nhấn tổ hợp phím hoặc cuộn trang) chỉ bằng câu lệnh tự nhiên hoặc giọng nói.

### Cách sử dụng
1. Chọn một hồ sơ AI hỗ trợ gọi công cụ (ví dụ **OpenAI-compatible**, **Azure OpenAI** hoặc **Ollama**) và chọn chế độ thao tác trong mục **Công cụ**: **Hỏi từng bước (mặc định)**, **Chạy thử không bấm (`Dry-run`)**, **Chỉ tay hướng dẫn (`Guide`)**, hoặc **Tự động (`Auto`, cần xác thực Windows Hello)**.
2. Nhập hoặc nói yêu cầu trực tiếp với Lim, ví dụ:
   - *"Mở Máy tính và tính giúp mình 125 nhân 48"*
   - *"Chuyển sang cửa sổ Notepad và gõ biên bản họp vừa rồi"*
   - *"Cuộn trang hiện tại xuống 3 lần"*
3. Lim sẽ tự quan sát các phần tử trên màn hình, sau đó **hiện hộp xác nhận ghi rõ thao tác sắp làm** (vị trí click, nội dung sẽ gõ, tổ hợp phím sẽ nhấn) trước khi thực hiện.

### Kiểm soát & An toàn khi chạy Computer Use
- **Luôn hỏi trước khi thao tác**: mọi thao tác nhấp chuột (`computer.click`), gõ phím (`computer.type`) và tổ hợp phím (`computer.hotkey`) đều ở mức **Hỏi xác nhận (`Ask`)** — không tự ý bấm hay gõ khi bạn chưa đồng ý.
- **Mở ứng dụng an toàn**: lệnh mở ứng dụng chỉ cho phép các ứng dụng văn phòng/tiện ích quen thuộc (`Calculator`, `Notepad`, `Paint`, `File Explorer`, `Chrome`, `Edge`, `Word`, `Excel`…) và địa chỉ web `https://` / `http://`; không cho phép mở trình dòng lệnh hay tệp script lạ qua đường này.
- **Dừng khẩn cấp mọi lúc**: nhấn **`Esc` 2 lần** ở bất kỳ đâu để dừng ngay lập tức, di chuyển chuột để Lim tự nhường quyền điều khiển, hoặc khoá màn hình (`Win + L`) để dừng toàn bộ thao tác.

---

## 12. Quyền công cụ cục bộ, Danh mục 33 công cụ & An toàn

Vào mục **Cài đặt → Bảo mật** (và **Công cụ**) để kiểm soát mọi quyền của Lim:

- **Thư mục được phép (Path Sandbox)**: mặc định Lim chỉ được thao tác trong thư mục làm việc riêng. Bạn có thể cấp thêm thư mục con cụ thể; hệ thống tự động chặn ổ đĩa gốc (`C:\`), thư mục hệ thống (`Windows`, `Program Files`), `C:\Users`, `AppData` và các thư mục chứa khoá/chứng thực (`.ssh`, `.aws`, `.gnupg`, `Credentials`, `Vault`).
- **4 mức quyền rõ ràng**:
  - **Tự động (`Auto`)**: chỉ áp dụng cho thao tác đọc an toàn hoặc mở ứng dụng trong danh sách an toàn cố định.
  - **Hỏi xác nhận (`Ask`)**: hiện đầy đủ nội dung sắp thực hiện để bạn duyệt (ghi tệp, đóng tiến trình, nhấp chuột / gõ phím / nhấn phím tắt tự động hoá màn hình).
  - **Windows Hello (`Passkey`)**: hiện chi tiết nội dung và yêu cầu xác thực **Windows Hello** từng lần (xoá tệp vào Thùng rác, chạy lệnh, chạy Python, quét mạng nội bộ, kiểm tra/bật bảo vệ Defender).
  - **Cấm cứng (`Denied`)**: tuyệt đối không cho phép tắt diệt virus, mở khoá Windows hoặc vượt rào kiểm duyệt.
- **Công cụ rủi ro tắt mặc định**: các công cụ nâng cao (chạy lệnh/Python, quét mạng LAN, Defender/Firewall, Voiceprint) đều **tắt sẵn**, chỉ bật khi bạn chủ động kích hoạt bằng Windows Hello, luôn hiển thị thanh cảnh báo khi chạy (có nút **Dừng ngay**), tự động dừng khi bạn khoá màn hình (`Win + L`) và ghi đầy đủ nhật ký trong mục **Nhật ký**.

### Danh mục đầy đủ 33 công cụ tích hợp trong Fizibox Lim Desktop

| Nhóm | Mã công cụ | Tên hiển thị | Chức năng | Quyền mặc định |
| --- | --- | --- | --- | --- |
| **Tệp & Tìm kiếm (5)** | `file.read` | Đọc & liệt kê tệp | Đọc và tìm kiếm tệp trong thư mục được cấp phép + Workspace | `Auto` |
| | `file.write` | Tạo & sửa tệp | Ghi tệp trong phạm vi cho phép (tự sao lưu bản cũ `.bak`) | `Ask` |
| | `file.delete` | Xoá tệp vào thùng rác | Đưa tệp vào Recycle Bin (không xoá vĩnh viễn) | `Passkey` |
| | `file.upload` | Tải tệp đính kèm | Đính kèm tệp trong phạm vi cho phép lên cuộc trò chuyện | `Auto` |
| | `docs.search` | Tìm kiếm tài liệu (FTS5) | Tìm siêu tốc theo tên tệp & nội dung bên trong PDF, Word, Excel, PowerPoint, Text | `Auto` |
| **Công việc & Lịch (4)** | `todo.list` | Xem việc & nhắc hẹn | Liệt kê việc cần làm và nhắc hẹn đang chờ | `Auto` |
| | `todo.add` | Thêm việc / đặt nhắc hẹn | Tạo việc mới hoặc đặt nhắc hẹn cục bộ | `Auto` |
| | `todo.complete` | Hoàn thành việc cần làm | Đánh dấu hoàn thành theo mã hoặc từ khoá | `Auto` |
| | `calendar.today` | Xem lịch họp (`.ics`) | Xem các cuộc họp hôm nay và sắp tới từ lịch `.ics` đã đồng bộ | `Auto` |
| **Tiện ích Media (1)** | `media.download` | Tải Video / Tách MP3 | Tải video/âm thanh để xem offline, tách MP3, tạo phụ đề `.srt` | `Ask` |
| **Điều khiển màn hình (6)** | `computer.observe` | Quan sát giao diện màn hình | Đọc danh sách cửa sổ & cây phần tử UI có đánh số (`#1..#80`) kèm toạ độ | `Auto` |
| | `computer.focus_window` | Chuyển cửa sổ ứng dụng | Đưa cửa sổ đang mở lên tiêu điểm trước khi thao tác | `Auto` |
| | `computer.click` | Nhấp chuột vào phần tử UI | Click / double-click / chuột phải theo `#id` hoặc toạ độ `(x, y)` | `Ask` |
| | `computer.type` | Gõ văn bản vào ứng dụng | Gõ văn bản tiếng Việt/Anh Unicode vào ô đang chọn | `Ask` |
| | `computer.hotkey` | Nhấn tổ hợp phím | Gửi tổ hợp phím tắt (`Ctrl+C`, `Ctrl+V`, `Enter`…) | `Ask` |
| | `computer.scroll` | Cuộn chuột | Cuộn lên hoặc xuống tại vị trí màn hình chỉ định | `Auto` |
| **Thiết bị & Giọng nói (5)** | `device.screenshot` | Chụp màn hình | Chụp toàn màn hình hoặc vùng chọn gửi cho AI phân tích | `Auto` |
| | `device.mic` | Micro & Giọng nói | Thu âm nói chuyện với AI hoặc nghe từ đánh thức | `Auto` |
| | `device.camera` | Camera | Chụp ảnh từ camera để phân tích | `Auto` |
| | `device.hand_gesture` | Cử chỉ bàn tay | Điều khiển cử chỉ hai bàn tay qua camera | `Ask` |
| | `voice.voiceprint` | Nhận diện giọng chủ | Lưu đặc trưng giọng chủ cục bộ để xác thực wake-word *(Rủi ro · Tắt mặc định)* | `Passkey` |
| **Lệnh & Ứng dụng (3)** | `app.launch` | Mở ứng dụng / trang web | Mở ứng dụng trong danh sách an toàn (`Auto`) hoặc mở URL (`Ask`) | `Auto` / `Ask` |
| | `shell.exec` | Chạy cmd / PowerShell | Thực thi lệnh shell cục bộ có giới hạn thời gian *(Rủi ro · Tắt mặc định)* | `Passkey` |
| | `shell.python` | Chạy mã Python | Thực thi script Python tạm trong Workspace *(Rủi ro · Tắt mặc định)* | `Passkey` |
| **Hệ thống & Mạng (4)** | `system.resources` | Đọc tài nguyên máy | Đọc CPU, RAM, ổ đĩa và danh sách tiến trình | `Auto` |
| | `system.kill_process` | Đóng tiến trình | Kết thúc một tiến trình đang chạy theo xác nhận | `Ask` |
| | `network.ports` | Xem cổng lắng nghe | Xem các kết nối và cổng đang mở trên máy cục bộ | `Auto` |
| | `network.scan` | Quét mạng nội bộ | Phát hiện thiết bị & dịch vụ trong mạng LAN *(Rủi ro · Tắt mặc định)* | `Passkey` |
| **An ninh Windows (2)** | `security.status` | Đọc trạng thái bảo mật | Kiểm tra Windows Update, tường lửa và Defender | `Auto` |
| | `security.remediate` | Bật bảo vệ / quét Defender | Bật lại tường lửa hoặc kích hoạt quét Defender *(Rủi ro · Tắt mặc định)* | `Passkey` |
| **Cấm cứng tuyệt đối (3)** | `denied.arbitrary_bypass` | Chạy mã bỏ qua kiểm duyệt | Tuyệt đối không cho thực thi lệnh tự do vượt danh mục | `Denied` |
| | `denied.disable_av` | Tắt diệt virus | Tuyệt đối không cho tắt phần mềm bảo vệ hoặc Windows Defender | `Denied` |
| | `denied.unlock_windows` | Mở khoá Windows | Tuyệt đối không cho mở khoá máy hoặc nhập hộ mật khẩu Windows | `Denied` |

### Kiểm soát cho quản trị viên doanh nghiệp (Registry / GPO)
Quản trị viên IT có thể khoá cứng các tính năng nâng cao tại khoá Registry:
`HKLM\SOFTWARE\Policies\Fizibox\LimDesktop\Tools`

| Tên giá trị | Kiểu | Tác dụng |
| --- | --- | --- |
| `DisableAllRiskyTools` | `REG_DWORD` (`1`) | Khoá toàn bộ công cụ rủi ro |
| `DisableShellExec` | `REG_DWORD` (`1`) | Khoá chạy cmd / PowerShell / Python |
| `DisableNetworkScan` | `REG_DWORD` (`1`) | Khoá quét mạng nội bộ |
| `DisableSecurityRemediate` | `REG_DWORD` (`1`) | Khoá thao tác Firewall / Defender |
| `DisableVoiceprint` | `REG_DWORD` (`1`) | Khoá đăng ký giọng chủ |
| `DisableByomMode` | `REG_DWORD` (`1`) | Chỉ cho phép dùng Fizibox Luna Copilot |
| `AllowedDirectories` | `REG_MULTI_SZ` hoặc `REG_SZ` (tách `;`) | Ghi đè và khoá cứng danh sách thư mục được phép truy cập |

> Nếu kho bí mật cục bộ (`secrets.dpapi`) bị hỏng do lỗi ổ đĩa, bạn có thể dùng nút **Đặt lại kho bí mật hỏng** ngay trong mục **Cài đặt → Bảo mật** — ứng dụng sẽ luôn sao lưu tệp cũ trước khi tạo kho mới.

---

## 13. Bảng phím tắt toàn cục

| Phím tắt | Chức năng |
| --- | --- |
| `Ctrl + Alt + Q` | Mở bảng **Hỗ trợ nhanh** |
| `Ctrl + Alt + S` | Chụp vùng màn hình để phân tích nhanh |
| `Ctrl + Alt + M` | Bật / tắt **Overlay phụ đề họp** (tắt sẽ dừng thu âm) |
| `Ctrl + Alt + Space` | Bấm nói lệnh trực tiếp với Lim (**Push-to-Talk**) |
| Nhấn nhanh `Ctrl + C` 2 lần | Mở **Hỗ trợ nhanh** với đoạn văn bản vừa sao chép |
| Nhấn nhanh `Esc` 2 lần | **Dừng khẩn cấp** mọi thao tác tự động & phản hồi đang chạy |

---

## 14. Câu hỏi thường gặp

- **Dữ liệu của tôi được lưu ở đâu?**
  Toàn bộ cấu hình, lịch sử trò chuyện, khoá mã hoá DPAPI, nhật ký và model giọng nói offline nằm hoàn toàn trên máy của bạn tại `%LocalAppData%\LimDesktop\`.
- **Nếu mở ứng dụng lần thứ hai thì sao?**
  Ứng dụng chỉ chạy một phiên bản duy nhất (Single-Instance); lần mở sau sẽ tự đánh thức cửa sổ đang chạy.
- **Lim có tự gửi ảnh chụp hay clipboard của tôi đi khi chưa hỏi không?**
  Không. Mọi thao tác chụp vùng, ghi hình, sao chép 2 lần hay chạy công cụ có tác động đều chờ bạn xác nhận rõ ràng trước khi thực hiện.
- **Mục «Tin Fizibox» và «Thông báo dịch vụ» gửi thông tin gì ra ngoài?**
  Chỉ gọi endpoint công khai `GET https://luna.fizibox.com/house-ads?placement=lim-desktop&tier={free|pro}&lang={vi|en}` (chỉ thêm `&tenant={slug}` khi bạn đang đăng nhập Fizibox Luna) — tuyệt đối không gửi token, email, mã máy, DPoP hay cookie. Bạn có thể tắt **Hiện Tin Fizibox** hoặc **Thông báo dịch vụ** ngay trên thanh đầu mục **Cài đặt**.
