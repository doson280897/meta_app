using Tooliko.Core;
using Tooliko.Tables;

namespace Tooliko.Tools.PitCalculator;

public sealed class PitCalculatorModule : TableModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new()
        {
            Title = "Calculate PIT", Description = "Tax withheld from freelancers and interns", Icon = "\uE8EF", Group = ToolGroup.Accounting, FillsWindow = true,
            Keywords = "thuế thu nhập cá nhân thue thu nhap ca nhan TNCN vãng lai vang lai cộng tác viên cong tac vien CTV thực tập sinh thuc tap sinh TTS hoa hồng hoa hong kế toán ke toan accountant personal income tax commission Fast Excel", Create = () => new PitView(),
        },
    ];

    protected override IReadOnlyDictionary<string, string> OwnVietnamese => PitCalculator.Vietnamese.Texts;

    public override void TakeSettings(AppSettings backup) => PitSettings.Current.Take(backup.Of<PitSettings>("PitCalculator"));
}
