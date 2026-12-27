## Tóm tắt / Summary

<!-- Thay đổi gì và vì sao. What changed and why. -->

Closes #

## Kiểm tra / Verification

<!-- Cách bạn đã kiểm (lệnh, ảnh chụp màn hình cho thay đổi UI). How you tested (commands, screenshots for UI changes). -->

- [ ] `dotnet build Lim.Desktop.slnx -c Release` — 0 lỗi / 0 errors
- [ ] `dotnet test Lim.Desktop.slnx -c Release` — đạt hết / all pass

## Cam kết / Checklist

- [ ] Mọi commit có `Signed-off-by` (`git commit -s`) — DCO, MPL-2.0
- [ ] Mã tự viết, không chép từ phần mềm độc quyền/dịch ngược / Original code, nothing copied from proprietary or decompiled sources
- [ ] Không có khóa API, chứng chỉ, địa chỉ nội bộ / No secrets, certificates or internal addresses
- [ ] Chỉ dùng gói công khai trên nuget.org / Public nuget.org packages only
- [ ] Chuỗi giao diện có cả tiếng Việt và tiếng Anh / UI strings localized (Vietnamese + English)
- [ ] UI theo Fizibox Design System (nếu có đổi UI) / UI follows the Fizibox Design System (if applicable)
- [ ] Không thêm cách dùng nhãn hiệu Fizibox mới / No new uses of Fizibox trademarks
