namespace Tooliko.InvoiceFiles;

/// <summary>What the fields of an XML invoice are called for people.</summary>
public static class FieldNames
{
    /// <summary>Others show the name from the file.</summary>
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["_File"] = "Tên file gốc", ["_NewName"] = "Tên file mới", ["_Direction"] = "Mua vào / Bán ra", ["_Status"] = "Trạng thái",
        ["_LineTax"] = "Hàng hóa - Tiền thuế (tính)", ["_LineTotal"] = "Hàng hóa - Tiền sau thuế (tính)",
        ["NMua > Ten"] = "Người mua - Tên công ty", ["NMua > HVTNMHang"] = "Người mua - Họ tên", ["NMua > MST"] = "Người mua - MST", ["NMua > DChi"] = "Người mua - Địa chỉ", ["NMua > MKHang"] = "Người mua - Mã KH",
        ["NMua > DCTDTu"] = "Người mua - Email", ["NMua > SDThoai"] = "Người mua - SĐT", ["NMua > CCCDan"] = "Người mua - CCCD",
        ["NBan > Ten"] = "Người bán - Tên công ty", ["NBan > MST"] = "Người bán - MST", ["NBan > DChi"] = "Người bán - Địa chỉ", ["NBan > DCTDTu"] = "Người bán - Email",
        ["NBan > SDThoai"] = "Người bán - SĐT", ["NBan > Fax"] = "Người bán - Fax", ["NBan > Website"] = "Người bán - Website", ["NBan > STKNHang"] = "Người bán - Số tài khoản", ["NBan > TNHang"] = "Người bán - Ngân hàng",
        ["TTChung > NLap"] = "Ngày lập", ["TTChung > KHMSHDon"] = "Ký hiệu mẫu số", ["TTChung > KHHDon"] = "Ký hiệu hóa đơn", ["TTChung > SHDon"] = "Số hóa đơn", ["TTChung > THDon"] = "Tên loại hóa đơn",
        ["TTChung > DVTTe"] = "Loại tiền tệ", ["TTChung > TGia"] = "Tỷ giá", ["TTChung > HTTToan"] = "Hình thức thanh toán", ["TTChung > MSTTCGP"] = "MST tổ chức giải pháp", ["TTChung > PBan"] = "Phiên bản XML",
        ["TToan > TgTCThue"] = "Tổng HĐ - Chưa thuế", ["TToan > TgTThue"] = "Tổng HĐ - Tiền thuế", ["TToan > TgTTTBSo"] = "Tổng HĐ - Thanh toán", ["TToan > TTCKTMai"] = "Tổng HĐ - Chiết khấu", ["TToan > TgTTTBChu"] = "Tổng HĐ - Bằng chữ",
        ["HHDVu > STT"] = "Hàng hóa - STT", ["HHDVu > TChat"] = "Hàng hóa - Tính chất", ["HHDVu > MHHDVu"] = "Hàng hóa - Mã", ["HHDVu > THHDVu"] = "Hàng hóa - Tên", ["HHDVu > DVTinh"] = "Hàng hóa - Đơn vị tính",
        ["HHDVu > SLuong"] = "Hàng hóa - Số lượng", ["HHDVu > DGia"] = "Hàng hóa - Đơn giá", ["HHDVu > TLCKhau"] = "Hàng hóa - % chiết khấu", ["HHDVu > STCKhau"] = "Hàng hóa - Tiền chiết khấu",
        ["HHDVu > ThTien"] = "Hàng hóa - Thành tiền", ["HHDVu > TSuat"] = "Hàng hóa - Thuế suất",
        ["LTSuat > TSuat"] = "Thuế - Thuế suất", ["LTSuat > ThTien"] = "Thuế - Tiền chưa thuế", ["LTSuat > TThue"] = "Thuế - Tiền thuế",
        ["HDon > MCCQT"] = "Mã của cơ quan thuế", ["HDon > DLQRCode"] = "Mã QR",
    };

    public static string Of(string column) => Labels.TryGetValue(column, out var label) ? label : column.StartsWith("TTKhac > ") ? "Khác - " + column[9..] : column;
}
