# Hướng dẫn cho AI Agent — FTPSys Pro

## 1. Quy tắc bắt buộc về Build, Commit Git & GitHub Releases

- **Mỗi khi build / đóng gói ứng dụng (build app), BẮT BUỘC phải đồng bộ phiên bản mới `<X.Y.Z>`, commit toàn bộ mã nguồn khớp 100% với bộ cài vừa build, gắn tag `v<X.Y.Z>` và đẩy đầy đủ lên Git (`main` + tag `v<X.Y.Z>`)**.
- **Mọi phiên bản bộ cài đặt (`FTPSys_Pro_Setup_v<X.Y.Z>.exe`) PHẢI luôn được đẩy lên mục GitHub Releases** tại `https://github.com/0xAndyNew/FTPSys-Pro/releases`.
- **KHÔNG để lệch giữa bộ cài và Git**: Không được chỉ build bộ cài cục bộ rồi bỏ quên commit/push mã nguồn và tag lên Git (trừ khi người dùng yêu cầu rõ ràng là chỉ build thử nghiệm và không đẩy Git).
- **KHÔNG commit file `.exe` hoặc thư mục `dist/` vào Git** (`dist/` được loại trừ trong `.gitignore`).
- Cơ chế phát hành lên **Releases** được tự động hóa qua `.github/workflows/build.yml` mỗi khi có **Git tag dạng `v<X.Y.Z>`** được đẩy lên remote `origin`.
- Do đó, bất cứ khi nào người dùng yêu cầu **build app**, **đóng gói**, **phát hành**, hoặc **cập nhật sau khi chỉnh sửa tính năng/sửa lỗi**:
  1. **LUÔN tăng số phiên bản `<X.Y.Z>` mới** trước khi build — **KHÔNG tái sử dụng tag đã tồn tại trên `origin`** (ví dụ `1.4.2` → `1.4.3` cho sửa lỗi/bổ sung nhỏ, hoặc `1.5.0` cho tính năng lớn).
  2. **LUÔN build, pass 100% unit tests và đóng gói thành công `dist/FTPSys_Pro_Setup_v<X.Y.Z>.exe`**.
  3. **LUÔN commit đầy đủ mã nguồn khớp bộ cài, gắn tag `v<X.Y.Z>` và đẩy cả `git push origin main` lẫn `git push origin v<X.Y.Z>`** để GitHub Releases có đúng bộ cài tương ứng.

---

## 2. Quy trình đóng gói & đẩy Release chuẩn

Khi thực hiện phát hành phiên bản mới `<X.Y.Z>`:

### Bước 1: Kiểm tra phiên bản hiện tại & đồng bộ số phiên bản mới
Kiểm tra tag mới nhất trên remote (`git ls-remote --tags origin`) và cập nhật đồng nhất phiên bản `<X.Y.Z>` tại tất cả các tệp sau:
- `Directory.Build.props` (`Version`, `AssemblyVersion`, `FileVersion`, `InformationalVersion`)
- `installer/FtpSysPro.iss` (`MyAppVersion`)
- `build.ps1` và `publish.ps1` (`$appVersion`)
- `src/FtpSysPro.Manager/app.manifest` và `src/FtpSysPro.Service/app.manifest` (`assemblyIdentity version`)
- `tests/FtpSysPro.Core.Tests/LocalizationTests.cs` (`Assert.Equal("<X.Y.Z>", Strings.AppVersion)`)
- `README.md` và `docs/HUONG_DAN_SU_DUNG.md` (tên file `FTPSys_Pro_Setup_v<X.Y.Z>.exe`)

### Bước 2: Build, Test & Đóng gói cục bộ
Chạy kịch bản chuẩn:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```
Điều kiện bắt buộc trước khi đẩy Git:
- Biên dịch `Release` trên `.NET 8 (net8.0-windows)` đạt **0 Error, 0 Warning**.
- Toàn bộ unit tests trong `tests/FtpSysPro.Core.Tests` **PASS 100%**.
- Publish **Self-Contained `win-x64`** vào `dist/publish/win-x64` thành công.
- Đóng gói Inno Setup tạo ra `dist/FTPSys_Pro_Setup_v<X.Y.Z>.exe` (và xóa các file `.exe` của phiên bản cũ trong `dist/`).

### Bước 3: Commit, Gắn Tag & Đẩy lên GitHub Releases
```powershell
git add -A
git commit -m "Release FTPSys Pro <X.Y.Z> (<tóm tắt ngắn gọn>)"
git tag -a v<X.Y.Z> -m "Release FTPSys Pro <X.Y.Z> (<tóm tắt ngắn gọn>)"
git push origin main
git push origin v<X.Y.Z>
```
Sau khi `git push origin v<X.Y.Z>` thành công, GitHub Actions (`.github/workflows/build.yml`) sẽ tự động:
1. Build Release, chạy toàn bộ unit tests.
2. Publish `.NET 8 Self-Contained (win-x64)` cho `FtpSysPro.Service` và `FtpSysPro.Manager`.
3. Biên dịch bộ cài Inno Setup `dist/FTPSys_Pro_Setup_v<X.Y.Z>.exe`.
4. Tạo **GitHub Release** tương ứng tag `v<X.Y.Z>` và đính kèm trực tiếp tệp cài đặt `.exe`.

---

## 3. Lưu ý kỹ thuật của dự án

- **Nền tảng đóng gói**: `.NET 8 (net8.0-windows)` dạng **Self-Contained `win-x64`** — bộ cài tự chứa đầy đủ runtime, không yêu cầu máy đích cài sẵn .NET Framework 4.8 hay .NET Runtime (hỗ trợ Windows 10/11 và Windows Server 2012 R2 → 2025 64-bit).
- **Bảo vệ cấu hình CI/CD**: Không tắt job `release` trong `.github/workflows/build.yml`, không đổi điều kiện kích hoạt `refs/tags/v*` hoặc đường dẫn artifact `dist/*.exe`.
- **Không phá vỡ kiểm tra đường dẫn**: Khi thêm hoặc chỉnh sửa tính năng liên quan đến đích sao lưu (Local/UNC, FTP, SFTP), luôn viết bổ sung unit test trong `tests/FtpSysPro.Core.Tests`.
