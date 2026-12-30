namespace Tooliko.Tools.InvoicesToExcel;

/// <summary>The Vietnamese texts of this tool. The key is the English text exactly as the code or page has it.</summary>
internal static class Vietnamese
{
    public static readonly Dictionary<string, string> Texts = new()
    {
        // ---- Excel
        ["Open Excel file"] = "Mở file Excel",
        ["Save to Excel…"] = "Lưu ra Excel…",
        ["Save to Excel"] = "Lưu ra Excel",
        ["Checks"] = "Kiểm tra",
        ["Invoices  {0:N0}"] = "Hóa đơn  {0:N0}",
        ["Checks  {0:N0}"] = "Kiểm tra  {0:N0}",
        ["Your company"] = "Công ty của bạn",
        ["Your company. It tells purchases from sales, and is found by itself when one company is in nearly all invoices."] =
            "Công ty của bạn, dùng để phân biệt mua vào và bán ra. Ứng dụng tự nhận ra khi một công ty có mặt trong gần như mọi hóa đơn.",
        ["Automatic"] = "Tự động",
        ["Double-click to open the file"] = "Nhấp đúp để mở file",
        ["Purchase"] = "Mua vào",
        ["Sale"] = "Bán ra",
        ["Purchases"] = "Mua vào",
        ["Sales"] = "Bán ra",
        ["Total"] = "Tổng",
        ["Replaced, not added up"] = "Đã bị thay thế, không cộng",
        ["Replacement"] = "Thay thế",
        ["Correction"] = "Điều chỉnh",
        ["1 item"] = "1 dòng hàng",
        ["{0} items"] = "{0} dòng hàng",
        ["{0} {1} {2}, tax {3}"] = "{0} {1} {2}, thuế {3}",
        ["{0:N0} repeated file{1} counted once"] = "{0:N0} file trùng chỉ tính một lần",
        ["Not in the report: {0}"] = "Không đưa vào báo cáo: {0}",
        ["Open your invoices to see them here, checked and added up."] = "Mở hóa đơn để xem ở đây, đã được kiểm tra và cộng tổng.",
        ["No problems found"] = "Không có vấn đề nào",
        ["None of these files can be used. The Checks page says why."] = "Không dùng được file nào trong số này. Trang Kiểm tra cho biết lý do.",
        ["Also make one sheet for each invoice"] = "Tạo thêm một sheet cho mỗi hóa đơn",
        ["Forget your own default and use the columns the app came with"] = "Bỏ mặc định của bạn và dùng các cột có sẵn của ứng dụng",
        ["Use default"] = "Dùng mặc định",
        ["Undo your changes to the columns"] = "Bỏ các thay đổi về cột",
        ["Save as default"] = "Lưu làm mặc định",
        ["{0} columns"] = "{0} cột",
        ["Changed from your default"] = "Đã khác mặc định của bạn",
        ["These are your default columns"] = "Đây là các cột mặc định của bạn",
        ["Move up"] = "Chuyển lên",
        ["Move down"] = "Chuyển xuống",
        ["Remove column"] = "Bỏ cột",
        ["Columns in the Excel file"] = "Các cột trong file Excel",
        ["Add"] = "Thêm",
        ["Search columns"] = "Tìm cột",
        ["Search more columns"] = "Tìm thêm cột",
        ["More columns"] = "Các cột khác",
        ["Saving…"] = "Đang lưu…",
        ["The file wasn't saved. If it is open in Excel, close it there first. {0}"] = "Chưa lưu được file. Nếu file đang mở trong Excel, hãy đóng lại trước. {0}",

        // ---- Invoices from before
        ["{0:N0} of {1:N0} invoices are already in an earlier Excel file"] = "{0:N0} trên {1:N0} hóa đơn đã có trong file Excel trước đó",
        ["Leave them out"] = "Bỏ các hóa đơn này",
        ["Already in {0}"] = "Đã có trong {0}",
        ["All of these invoices are already in an earlier Excel file."] = "Tất cả hóa đơn này đã có trong file Excel trước đó.",
    };
}
