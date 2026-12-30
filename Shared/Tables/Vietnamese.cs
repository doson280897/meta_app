namespace Tooliko.Tables;

/// <summary>The Vietnamese texts of this library, and those that several tools for lists use. The key is the English text exactly as the code or page has it.</summary>
internal static class Vietnamese
{
    public static readonly Dictionary<string, string> Texts = new()
    {
        // ---- Files
        ["Open…"] = "Mở…",
        ["Open another file"] = "Mở file khác",
        ["Reading…"] = "Đang đọc…",
        ["Excel and CSV|*.xlsx;*.xlsm;*.csv"] = "Excel và CSV|*.xlsx;*.xlsm;*.csv",
        ["Read the files again"] = "Đọc lại các file",
        ["There are no rows in this file."] = "File này không có dòng dữ liệu nào.",
        ["There are several files for \"{0}\". Please open only one."] = "Có nhiều file cùng thuộc mục \"{0}\". Bạn chỉ mở một file thôi nhé.",
        ["These columns are missing: {0}"] = "Thiếu các cột: {0}",
        ["This is an old Excel file (.xls) or it has a password. Save it in Excel as .xlsx without a password."] = "File này là Excel đời cũ (.xls) hoặc có mật khẩu. Hãy mở bằng Excel rồi lưu lại thành .xlsx không mật khẩu.",
        ["This Excel file is damaged."] = "File Excel này bị hỏng.",
        ["This isn't an Excel file (.xlsx) or CSV file."] = "Đây không phải file Excel (.xlsx) hay CSV.",
        ["The file can't be opened. {0}"] = "Không mở được file. {0}",

        // ---- Lists
        ["To check"] = "Cần kiểm tra",
        ["Copy"] = "Sao chép",
        ["Copies the rows below, ready for Excel or a message"] = "Sao chép các dòng bên dưới để dán vào Excel hoặc tin nhắn",
        ["{0:N0} rows copied"] = "Đã sao chép {0:N0} dòng",
        ["The clipboard is in use. Please try again."] = "Clipboard đang bận. Bạn thử lại nhé.",
        ["Nothing found"] = "Không tìm thấy",
        ["{0:N0} selected"] = "Đã chọn {0:N0}",

        // ---- Excel
        ["Show in Excel"] = "Xem trong Excel",
        ["Opening Excel…"] = "Đang mở Excel…",
        ["{0} isn't there any more."] = "{0} không còn ở chỗ cũ.",
        ["This PC doesn't have Excel, so the files were opened without going to the row."] = "Máy này không có Excel nên file được mở mà không nhảy tới dòng.",
        ["Excel is busy. Finish what is open there, such as a cell that is being edited, and try again."] = "Excel đang bận. Hãy hoàn tất việc đang dở trong Excel, ví dụ ô đang nhập, rồi thử lại.",
        ["Excel reports a problem. {0}"] = "Excel báo lỗi. {0}",
        ["Close Excel files"] = "Đóng file Excel",
        ["Only closes the files that this tool opened"] = "Chỉ đóng những file do công cụ này mở",
        ["Closing the Excel files…"] = "Đang đóng file Excel…",
        ["{0} is no longer in row {1}. If you changed the file, save it and read the files again."] = "{0} không còn ở dòng {1}. Nếu bạn đã sửa file, hãy lưu file rồi bấm đọc lại.",
        ["row {0} is hidden by a filter."] = "dòng {0} đang bị bộ lọc ẩn đi.",
    };
}
