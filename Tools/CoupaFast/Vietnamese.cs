namespace Tooliko.Tools.CoupaFast;

/// <summary>The Vietnamese texts of this tool. The key is the English text exactly as the code or page has it.</summary>
internal static class Vietnamese
{
    public static readonly Dictionary<string, string> Texts = new()
    {
        ["Compare Coupa and Fast"] = "Đối chiếu Coupa và Fast",
        ["Find invoices that are missing or different"] = "Tìm hóa đơn bị thiếu hoặc bị lệch giữa hai bên",

        // ---- Files
        ["Customer list"] = "Danh sách mã khách",
        ["Coupa code and customer code"] = "Mã Coupa và mã khách",
        ["Invoices from Coupa"] = "Hóa đơn xuất từ Coupa",
        ["Purchase invoices from Fast"] = "Hóa đơn mua xuất từ Fast",
        ["{0:N0} customers"] = "{0:N0} mã khách",
        ["{0:N0} invoices"] = "{0:N0} hóa đơn",
        ["Choose the customer list"] = "Chọn danh sách mã khách",
        ["Choose the list from {0}"] = "Chọn file xuất từ {0}",
        ["Open the customer list first"] = "Hãy mở danh sách mã khách trước",
        ["It tells which supplier in Coupa is which customer in Fast. You can also drop all three files here. Nothing leaves this PC."] = "File này cho biết nhà cung cấp trên Coupa là mã khách nào trong Fast. Bạn cũng có thể thả cả ba file vào đây. Dữ liệu không rời khỏi máy này.",
        ["Now open the lists from Coupa and Fast"] = "Tiếp theo, mở file Coupa và file Fast",
        ["Now open the list from {0}"] = "Tiếp theo, mở file {0}",
        ["The result appears here as soon as both are open."] = "Kết quả sẽ hiện ở đây ngay khi có đủ hai file.",
        ["This isn't the customer list and not a list from Coupa or Fast."] = "Đây không phải danh sách mã khách, cũng không phải file xuất từ Coupa hay Fast.",
        ["This file belongs to \"{0}\", not to \"{1}\"."] = "File này thuộc mục \"{0}\", không phải mục \"{1}\".",
        ["Saved on {0}"] = "Lưu ngày {0}",
        ["When the invoices were last changed in Coupa"] = "Khoảng ngày cập nhật hóa đơn trên Coupa",
        ["When the invoices were recorded in Fast"] = "Khoảng ngày chứng từ trong Fast",
        ["Only {0:N0} of {1:N0} invoices from Coupa are in Fast. Are both files from the same period? Coupa: {2}. Fast: {3}."] = "Chỉ {0:N0} / {1:N0} hóa đơn Coupa có trong Fast. Hai file có cùng kỳ không? Coupa: {2}. Fast: {3}.",
        ["The customer list doesn't have {0:N0} suppliers from Coupa. Is it the current one?"] = "Danh sách mã khách thiếu {0:N0} nhà cung cấp của Coupa. Đây có phải danh sách mới nhất không?",

        // ---- Result
        ["{0:N0} invoices to check"] = "{0:N0} hóa đơn cần kiểm tra",
        ["1 invoice to check"] = "1 hóa đơn cần kiểm tra",
        ["Everything matches"] = "Tất cả đều khớp",
        ["{0:N0} of {1:N0} invoices from Coupa match Fast"] = "{0:N0} / {1:N0} hóa đơn Coupa khớp với Fast",
        ["Missing in Fast"] = "Thiếu trong Fast",
        ["Missing in Coupa"] = "Thiếu trong Coupa",
        ["Different"] = "Lệch số liệu",
        ["Payment term"] = "Hạn thanh toán",
        ["Matching"] = "Khớp",
        ["Not compared"] = "Không đối chiếu",
        ["In Fast without coming from Coupa, such as expense claims, and invoices that Coupa hasn't approved"] = "Có trong Fast nhưng không đi qua Coupa, như phiếu chi phí, và hóa đơn Coupa chưa duyệt",
        ["Search numbers, suppliers and amounts"] = "Tìm số hóa đơn, nhà cung cấp, số tiền",
        ["Search invoices"] = "Tìm hóa đơn",
        ["Nothing here"] = "Không có hóa đơn nào",
        ["Invoice"] = "Hóa đơn",
        ["Supplier"] = "Nhà cung cấp",
        ["Result"] = "Kết quả",
        ["Missing"] = "Thiếu",
        ["Results"] = "Kết quả đối chiếu",

        // ---- Explanations
        ["Not in Fast"] = "Chưa có trong Fast",
        ["Not in Coupa"] = "Không có trong Coupa",
        ["Matches"] = "Khớp",
        ["Not from Coupa"] = "Không đi qua Coupa",
        ["Not approved in Coupa: {0}"] = "Coupa chưa duyệt: {0}",
        ["In Fast, but not approved in Coupa: {0}"] = "Đã ghi trong Fast nhưng Coupa chưa duyệt: {0}",
        ["The customer list doesn't have supplier {0}"] = "Danh sách mã khách không có nhà cung cấp {0}",
        ["It is in Coupa several times, but only once in Fast"] = "Có nhiều lần trong Coupa nhưng chỉ một lần trong Fast",
        ["It is in Fast several times, but only once in Coupa"] = "Có nhiều lần trong Fast nhưng chỉ một lần trong Coupa",
        ["Created on {0}, but this Fast list begins with {1:MM/yyyy}: it may be in the period before"] = "Tạo ngày {0}, còn file Fast này chỉ có từ tháng {1:MM/yyyy}: có thể đã ghi ở kỳ trước",
        ["Fast has Coupa number {0} for it, but the Coupa list doesn't have the invoice"] = "Fast ghi số phiếu Coupa {0}, nhưng file Coupa không có hóa đơn này",
        ["Other invoices of this supplier are in Coupa. This one was entered by hand"] = "Nhà cung cấp này có hóa đơn trên Coupa, riêng hóa đơn này được nhập tay",
        ["Amount: Fast has {0} more"] = "Số tiền: Fast nhiều hơn {0}",
        ["Amount: Fast has {0} less"] = "Số tiền: Fast ít hơn {0}",
        ["Amount: one of them has none"] = "Số tiền: một bên để trống",
        ["Tax"] = "Tiền thuế",
        ["Currency"] = "Tiền tệ",
        ["Invoice number"] = "Số hóa đơn",
        ["Invoice date"] = "Ngày hóa đơn",
        ["Supplier: should be {0}, Fast has {1} {2}"] = "Nhà cung cấp: đúng ra là {0}, Fast ghi {1} {2}",
        ["Coupa row {0}"] = "Coupa dòng {0}",
        ["Fast row {0}"] = "Fast dòng {0}",

        // ---- Excel
        ["Show both files side by side in Excel"] = "Xem hai file cạnh nhau trong Excel",

        // ---- Copy
        ["Supplier in Coupa"] = "Mã Coupa",
        ["Customer in Fast"] = "Mã khách Fast",
        ["Details"] = "Chi tiết",
        ["Requester"] = "Người yêu cầu",
        ["Entry in Fast"] = "Chứng từ Fast",
        ["Coupa row"] = "Dòng Coupa",
        ["Fast row"] = "Dòng Fast",
    };
}
