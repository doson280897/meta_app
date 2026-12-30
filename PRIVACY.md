# Privacy

Tooliko has no account, no advertising and no usage statistics. It doesn't send anything about you or your files to its author.

## What stays on your PC

Settings, the tools you downloaded, saved album pages, pictures, prompts, the list of invoices you already handled, sign-ins to websites and the error log are in the `data` folder beside `Tooliko.exe` (or in `%LOCALAPPDATA%\Tooliko` when that folder can't be written to). Invoices are read on your PC only. A backup is a file that you save yourself. It holds your settings, the names of your tools, saved album pages, the list of handled invoices and the name of the PC.

## When the app uses the internet

As with every connection, the other side sees your IP address. It can also see the name and version of the app.

| What | Where | When |
| --- | --- | --- |
| Looking for new versions of the app and the tools | GitHub | A few seconds after the start and every 4 hours. You can turn this off in the update window. The list of tools is also read when you open the Tool library. |
| Downloading a new version | GitHub | When you press "Update now" |
| Downloading or updating a tool | GitHub | When you press the button for it. GitHub can see which tool it is |
| Albums | The websites whose addresses you enter | When you open, download or check them. While Albums is in use, it looks for new pictures on saved pages by itself. You can turn this off in its menu |
| YouTube and NhacCuaTui | The websites themselves, and Google or Facebook for the sign-in | When you open these tools. They run in Microsoft Edge WebView2, a part of Windows. The app doesn't see or save your password. WebView2 can ask Microsoft whether a page is safe |
| Create Images | Hugging Face and GitHub | When you open its setup, for the list of models, and when you download a model. Your ideas, prompts and pictures aren't sent anywhere: the pictures are made on your PC |

The websites have privacy policies of their own: [YouTube and Google](https://policies.google.com/privacy), [NhacCuaTui](https://www.nhaccuatui.com/), [GitHub](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement), [Hugging Face](https://huggingface.co/privacy). WebView2 and .NET are made by [Microsoft](https://privacy.microsoft.com/privacystatement). Windows can report crashes of any program to Microsoft. That depends on the settings of Windows.

## Removing everything

Delete `Tooliko.exe` and the `data` folder beside it. Nothing was installed. If they exist, you can also delete `%LOCALAPPDATA%\Tooliko` and `%TEMP%\.net\Tooliko`, and the folders called `MetaApp` in the same places, from versions before 0.2.19.

Questions: doson280897@gmail.com

# Quyền riêng tư

Tooliko không có tài khoản, không quảng cáo và không thống kê việc sử dụng. Ứng dụng không gửi bất cứ thông tin nào về bạn hay các tệp của bạn cho tác giả.

## Những gì chỉ ở trên máy của bạn

Cài đặt, các công cụ đã tải, trang album đã lưu, ảnh, prompt, danh sách hóa đơn đã xử lý, thông tin đăng nhập các trang web và nhật ký lỗi nằm trong thư mục `data` cạnh `Tooliko.exe` (hoặc trong `%LOCALAPPDATA%\Tooliko` nếu không ghi được vào thư mục đó). Hóa đơn chỉ được đọc trên máy của bạn. Bản sao lưu là một file do bạn tự lưu, gồm cài đặt, tên các công cụ của bạn, trang album đã lưu, danh sách hóa đơn đã xử lý và tên máy.

## Khi nào ứng dụng dùng mạng

Như mọi kết nối mạng, phía bên kia thấy được địa chỉ IP của bạn. Họ cũng có thể thấy tên và phiên bản của ứng dụng.

| Việc | Kết nối tới | Khi nào |
| --- | --- | --- |
| Tìm phiên bản mới của ứng dụng và công cụ | GitHub | Vài giây sau khi mở và mỗi 4 giờ. Có thể tắt trong cửa sổ cập nhật. Danh sách công cụ cũng được đọc khi bạn mở Kho công cụ. |
| Tải phiên bản mới | GitHub | Khi bạn bấm "Cập nhật ngay" |
| Tải hoặc cập nhật một công cụ | GitHub | Khi bạn bấm nút của công cụ đó. GitHub thấy được đó là công cụ nào |
| Album ảnh | Các trang web có địa chỉ bạn nhập | Khi bạn mở, tải hoặc kiểm tra. Khi đang dùng Album ảnh, công cụ tự tìm ảnh mới ở các trang đã lưu. Có thể tắt trong menu của công cụ |
| YouTube và NhacCuaTui | Chính các trang đó, và Google hoặc Facebook khi đăng nhập | Khi bạn mở các công cụ này. Chúng chạy trong Microsoft Edge WebView2, một phần của Windows. Ứng dụng không thấy và không lưu mật khẩu của bạn. WebView2 có thể hỏi Microsoft xem một trang có an toàn không |
| Tạo ảnh | Hugging Face và GitHub | Khi bạn mở phần cài đặt của công cụ, để lấy danh sách mô hình, và khi bạn tải mô hình. Ý tưởng, prompt và ảnh không được gửi đi đâu: ảnh được tạo ngay trên máy của bạn |

Các trang web có chính sách riêng: [YouTube và Google](https://policies.google.com/privacy), [NhacCuaTui](https://www.nhaccuatui.com/), [GitHub](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement), [Hugging Face](https://huggingface.co/privacy). WebView2 và .NET là của [Microsoft](https://privacy.microsoft.com/privacystatement). Windows có thể báo lỗi của bất kỳ chương trình nào cho Microsoft, tùy theo cài đặt của Windows.

## Xóa toàn bộ

Xóa `Tooliko.exe` và thư mục `data` bên cạnh. Không có gì được cài vào máy. Nếu có, bạn cũng có thể xóa `%LOCALAPPDATA%\Tooliko` và `%TEMP%\.net\Tooliko`, cùng các thư mục tên `MetaApp` ở cùng chỗ, từ những bản trước 0.2.19.

Câu hỏi: doson280897@gmail.com
