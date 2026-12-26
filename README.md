# Lim Desktop

**Lim Desktop** là ứng dụng trợ lý AI đa phương tiện trên Windows thuộc hệ sinh thái **Luna** (viết bằng **.NET 10, WPF + WPF-UI** theo Fizibox Design System v3.1/v3.2, phát hành dưới giấy phép **MPL-2.0**).

## Tính năng chính

- **Hai chế độ kết nối AI bình đẳng (`IAiProvider`)**:
  - **Luna Copilot API**: kết nối trực tiếp hệ thống Luna Cloud qua `/api/mobile/v1` (ghép nối bằng mã `POST /pair` hoặc Email OTP, chat streaming SSE, upload tệp/ảnh, đồng bộ hội thoại & thông báo).
  - **BYOM (Bring Your Own Model)**: tự kết nối tới model AI của riêng bạn (OpenAI-compatible, Anthropic, Gemini, Azure OpenAI, Ollama / LM Studio chạy cục bộ) với API key mã hoá bằng Windows DPAPI.
- **Bộ công cụ cục bộ an toàn (Permission & Sandbox First)**:
  - 4 mức quyền (`Auto`, `Ask`, `Passkey`, `Denied`) + Path Sandbox chặn thư mục hệ thống và kho chứng thực.
  - Các công cụ rủi ro (chạy lệnh/Python, quét mạng, Defender/Firewall, voiceprint) **tắt mặc định**, bật qua **Windows Hello**, luôn có dấu hiệu hiển thị khi chạy, ghi nhật ký cục bộ và hỗ trợ khoá cứng bằng **Registry/GPO** — xem [docs/risky-tools-policy.md](./docs/risky-tools-policy.md).
- **Trải nghiệm Desktop năng suất cao**:
  - Bong bóng trợ lý nổi (Floating Bubble) trong suốt, bảng thao tác nhanh.
  - Dịch / Tóm tắt / Phân tích nhanh từ clipboard, phím tắt toàn cục, chụp vùng & quay vùng màn hình.
  - Nhận diện giọng nói tiếng Việt offline (`sherpa-onnx` VietASR Apache-2.0) & TTS.
- **Họp & Phiên dịch trực tiếp**:
  - Overlay phụ đề nổi song ngữ trong suốt (`WS_EX_NOACTIVATE`), không cướp focus cửa sổ họp (Zoom, Teams, Google Meet).
- **Cập nhật an toàn**:
  - Delta auto-updater kiểm tra SHA-256, chống junction/symlink (`ReparsePoint`) và kiểm tra ACL.

## Tài liệu

- [Kiến trúc & Kế hoạch triển khai (Phase 1 → Phase 4)](./docs/architecture-and-plan.md)
- [Chính sách kiểm soát & tắt công cụ rủi ro (Registry / GPO)](./docs/risky-tools-policy.md)
- [Chính sách bảo mật](./SECURITY.md)
- [Hướng dẫn đóng góp & DCO](./CONTRIBUTING.md)
- [Chính sách nhãn hiệu (Trademarks)](./TRADEMARKS.md)

## Yêu cầu & Build

- Windows 10/11 (x64/ARM64)
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- Chỉ sử dụng các gói công khai từ `nuget.org` (không yêu cầu feed nội bộ).

```bash
dotnet restore
dotnet build
dotnet test
```

## Giấy phép

Mã nguồn phát hành theo [Mozilla Public License 2.0](./LICENSE) (MPL-2.0): bạn được dùng, sửa, phân phối và ghép Lim Desktop với mã đóng; tệp nào của Lim Desktop bạn sửa và phân phối thì phải công bố mã nguồn của tệp đó theo MPL-2.0. Thư viện bên thứ ba giữ giấy phép riêng của chúng.

Giấy phép mã nguồn **không** bao gồm quyền dùng nhãn hiệu. Các nhãn hiệu có tiền tố **Fizibox** (Fizibox, Fizibox Lim, Fizibox Luna, Fizibox.OS…) và logo thuộc Fizibox Corp — bản fork phân phối lại phải bỏ các nhãn hiệu này, đổi tên và logo, xem [Chính sách nhãn hiệu](./TRADEMARKS.md).