namespace Tooliko.Tools.RenameInvoices;

/// <summary>The Vietnamese texts of this tool. The key is the English text exactly as the code or page has it.</summary>
internal static class Vietnamese
{
    public static readonly Dictionary<string, string> Texts = new()
    {
        // ---- Remarks about one file
        ["Same as {0}"] = "Giống file {0}",
        ["Inside a ZIP file. Use a new folder for it."] = "Nằm trong file ZIP. Hãy lưu vào thư mục mới.",
        ["In {0}"] = "Trong {0}",

        // ---- Renaming
        ["File name pattern"] = "Mẫu tên file",
        ["Parts you can use:\n{0}"] = "Các phần có thể dùng:\n{0}",
        ["Where to save"] = "Nơi lưu",
        ["Copies in a new folder"] = "Bản sao trong thư mục mới",
        ["Rename the files here"] = "Đổi tên ngay tại chỗ",
        ["The new names appear here first. Nothing changes until you press Rename."] = "Tên mới hiện ở đây trước. Không có gì thay đổi cho đến khi bạn nhấn Đổi tên.",
        ["Files"] = "Các file",
        ["New name"] = "Tên mới",
        ["Undo"] = "Hoàn tác",
        ["Rename"] = "Đổi tên",
        ["Rename {0:N0} file{1}"] = "Đổi tên {0:N0} file",
        ["{0:N0} to check, in yellow"] = "{0:N0} cần kiểm tra, màu vàng",
        ["{0:N0} without a name: type one, or they stay as they are"] = "{0:N0} chưa có tên: hãy gõ tên, nếu không sẽ giữ nguyên",
        ["{0:N0} exact cop{1} switched off"] = "{0:N0} file trùng đã bỏ chọn",
        ["Rename {0:N0} files where they are? You can undo it until you rename again or close the app."] =
            "Đổi tên {0:N0} file ngay tại chỗ? Bạn có thể hoàn tác cho đến khi đổi tên lần nữa hoặc đóng ứng dụng.",
        ["Rename files"] = "Đổi tên file",
        ["{0:N0} file{1} renamed"] = "Đã đổi tên {0:N0} file",
        ["{0:N0} file{1} saved in {2}"] = "Đã lưu {0:N0} file vào {2}",
        [". Files without a name are in \"Not recognized\" there."] = ". File chưa có tên nằm trong thư mục \"Not recognized\" ở đó.",
        ["  ·  {0:N0} failed: {1}: {2}"] = "  ·  {0:N0} lỗi: {1}: {2}",
        ["Stopped. The files so far are in {0}"] = "Đã dừng. Các file đã xong nằm trong {0}",
        ["Nothing was saved. {0}"] = "Chưa lưu được gì. {0}",
        ["The old names are back"] = "Đã trả lại tên cũ",
        ["{0:N0} files couldn't get their old name back, such as {1}"] = "{0:N0} file không lấy lại được tên cũ, ví dụ {1}",

        // ---- Invoices from before
        ["Already renamed on {0}"] = "Đã đổi tên ngày {0}",
        ["{0:N0} already renamed before"] = "{0:N0} file đã từng đổi tên",
    };
}
