namespace Tooliko.InvoiceFiles;

/// <summary>The Vietnamese texts of this library, and those that several invoice tools use. The key is the English text exactly as the code or page has it.</summary>
internal static class Vietnamese
{
    public static readonly Dictionary<string, string> Texts = new()
    {
        // ---- Files
        ["Clear"] = "Xóa danh sách",
        ["Empty the list. Your files stay where they are."] = "Làm trống danh sách. Các file của bạn vẫn ở nguyên chỗ cũ.",
        ["Files…"] = "Chọn file…",
        ["Folder…"] = "Chọn thư mục…",
        ["Reading files"] = "Đang đọc file",
        ["Reading {0:N0} of {1:N0} files"] = "Đang đọc {0:N0} trên {1:N0} file",
        ["Looking for invoices…"] = "Đang tìm hóa đơn…",
        ["Open or drop your invoices here"] = "Mở hoặc kéo thả hóa đơn vào đây",
        ["XML, HTML, PDF and ZIP, with all folders inside. Nothing leaves this PC."] = "XML, HTML, PDF và ZIP, gồm cả thư mục con. Không có gì được gửi ra khỏi máy này.",
        ["All invoice tools use these files."] = "Các công cụ hóa đơn đều dùng các file này.",

        // ---- Products
        ["The products don't add up to the printed total"] = "Tổng các mặt hàng không khớp với tổng tiền trên hóa đơn",
        ["Quantity × price isn't the amount"] = "Số lượng × đơn giá không bằng thành tiền",
        ["Remark"] = "Ghi chú",
        ["Seller"] = "Người bán",
        ["Buyer"] = "Người mua",
        ["Choose a folder with invoices"] = "Chọn thư mục chứa hóa đơn",
        ["Choose invoices"] = "Chọn hóa đơn",
        ["Invoices|*.xml;*.html;*.htm;*.pdf;*.zip"] = "Hóa đơn|*.xml;*.html;*.htm;*.pdf;*.zip",
        ["Stopped. No files were added."] = "Đã dừng. Chưa thêm file nào.",
        ["{0} folder{1} with earlier results left out"] = "Bỏ qua {0} thư mục chứa kết quả lần trước",
        ["{0} ZIP file{1} can't be opened"] = "Không mở được {0} file ZIP",

        // ---- Remarks about one file
        ["No invoice number or date found"] = "Không tìm thấy số và ngày hóa đơn",
        ["No invoice number found"] = "Không tìm thấy số hóa đơn",
        ["No invoice date found"] = "Không tìm thấy ngày hóa đơn",
        ["Not an invoice"] = "Không phải hóa đơn",
        ["Damaged XML file"] = "File XML bị lỗi",
        ["Damaged PDF file"] = "File PDF bị lỗi",
        ["Can't be read"] = "Không đọc được",
        ["Protected by a password"] = "File có mật khẩu",
        ["Scanned picture without text"] = "Ảnh quét không đọc được chữ",
        ["Can't be opened: {0}"] = "Không mở được: {0}",
        ["the file is too large"] = "file quá lớn",
        ["it is no longer in the ZIP file"] = "không còn trong file ZIP",
        ["Read from a picture, please check"] = "Đọc từ ảnh, vui lòng kiểm tra",
        ["Read from a picture, please check: {0}"] = "Đọc từ ảnh, vui lòng kiểm tra: {0}",
        ["Has several invoices, named after the first one"] = "Có nhiều hóa đơn, đặt tên theo hóa đơn đầu tiên",
        ["Could also be {0}"] = "Cũng có thể là {0}",
        ["Number could also be {0}"] = "Số cũng có thể là {0}",
        ["Number isn't certain"] = "Số chưa chắc chắn",
        ["Date could also be {0}"] = "Ngày cũng có thể là {0}",
        ["Date isn't certain"] = "Ngày chưa chắc chắn",
        ["Date and symbol are from different years ({0} and {1})"] = "Ngày và ký hiệu khác năm ({0} và {1})",
        ["Details from {0}"] = "Thông tin lấy từ {0}",
        ["No. {0}"] = "Số {0}",

        // ---- Renaming
        ["File name"] = "Tên file",
        ["Save"] = "Lưu",
        ["{0:N0} of {1:N0}"] = "{0:N0} trên {1:N0}",

        // ---- Excel
        ["Invoices"] = "Hóa đơn",
        ["Columns"] = "Cột",
        ["The file can't be opened. {0}"] = "Không mở được file. {0}",
        ["Original columns"] = "Cột ban đầu",

        // ---- Remembered invoices
        ["Remembered invoices"] = "Hóa đơn đã ghi nhớ",
        ["Forget all…"] = "Quên tất cả…",
        ["1 invoice"] = "1 hóa đơn",
        ["{0:N0} invoices"] = "{0:N0} hóa đơn",
        ["You are told when an invoice was already renamed or saved to Excel. Only on this PC and in your backups."] = "Ứng dụng báo khi một hóa đơn đã từng được đổi tên hoặc lưu ra Excel. Chỉ lưu trên máy này và trong bản sao lưu của bạn.",
        ["Forget which invoices were renamed and saved to Excel? The files themselves stay. You won't be told anymore when one of these invoices comes back."] = "Quên những hóa đơn đã đổi tên và lưu ra Excel? Các file vẫn còn. Bạn sẽ không được báo nữa khi gặp lại các hóa đơn này.",
    };
}
