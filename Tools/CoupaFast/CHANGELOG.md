## 1.0.0

- New tool: compares the invoices in Coupa with what is recorded in Fast
- Open the customer list first, then the lists from Coupa and Fast. The tool recognizes them by their columns, so you can also drop all three at once
- Refuses a wrong file, shows which days each list covers, and warns when Coupa and Fast seem to be from different periods
- Shows right away what is missing on one side and what is different: amount, tax, currency, date, invoice number, supplier and payment term
- Click the row numbers of an invoice to go there in Excel. A difference opens both files side by side, and colors the cells: red is different, yellow is missing, blue is another payment term. The colors aren't saved when you close the file. It also finds the row after you sorted the file
- A button closes the Excel files that the tool opened, and leaves yours open
- Finds invoices that Fast has with a shortened number, and says when a missing one may be in the period before

### Tiếng Việt

- Công cụ mới: đối chiếu hóa đơn trên Coupa với số liệu đã ghi trong Fast
- Mở danh sách mã khách trước, rồi tới file Coupa và file Fast. Công cụ tự nhận ra từng file theo tên cột, nên bạn có thể thả cả ba file cùng lúc
- Không nhận nhầm file, hiện rõ mỗi file gồm những ngày nào, và cảnh báo khi hai file Coupa và Fast có vẻ khác kỳ
- Báo ngay hóa đơn bị thiếu ở một bên và chỗ bị lệch: số tiền, thuế, loại tiền, ngày, số hóa đơn, nhà cung cấp và hạn thanh toán
- Nhấn vào số dòng của hóa đơn để nhảy tới đó trong Excel. Chỗ bị lệch thì mở hai file cạnh nhau và tô màu ô cần xem: đỏ là lệch, vàng là thiếu, xanh là khác hạn thanh toán. Màu không được lưu khi bạn đóng file. Bạn sắp xếp lại file thì vẫn tìm ra dòng
- Có nút đóng các file Excel do công cụ mở, file bạn tự mở thì giữ nguyên
- Vẫn tìm ra hóa đơn bị Fast ghi thiếu ký tự trong số hóa đơn, và cho biết khi hóa đơn thiếu có thể nằm ở kỳ trước
