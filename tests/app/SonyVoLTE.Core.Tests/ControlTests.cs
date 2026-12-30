using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class ControlTests
{
    [TestMethod]
    [DataRow(980, 3, 120, 163, DisplayName = "기본")]
    [DataRow(980, 3, 190.2, 191, DisplayName = "긴 문구만큼 넓어진다")]
    [DataRow(980, 3, 400, 208, DisplayName = "208에서 줄을 바꾼다")]
    [DataRow(600, 3, 400, 163, DisplayName = "좁은 창에서는 163을 넘지 않는다")]
    [DataRow(464, 4, 120, 104, DisplayName = "좁으면 같이 나눈다")]
    [DataRow(320, 4, 120, 96, DisplayName = "96까지만 줄인다")]
    [DataRow(320, 0, 120, 163, DisplayName = "버튼이 없다")]
    public void Buttons_share_one_width(double width, int count, double widestText, double expected) =>
        Assert.AreEqual(expected, BottomBarLayout.ButtonWidth(width, count, widestText));

    [TestMethod]
    public void Status_gets_the_rest_of_the_row()
    {
        Assert.AreEqual(980 - (3 * 179), BottomBarLayout.StatusWidth(980, 3, 163));
        Assert.AreEqual(0, BottomBarLayout.StatusWidth(300, 3, 163));
        Assert.IsTrue(BottomBarLayout.IsNarrow(899.9));
        Assert.IsFalse(BottomBarLayout.IsNarrow(900));
    }

    [TestMethod]
    public void Input_is_blocked_for_half_a_second_after_each_switch()
    {
        var time = new ManualTime();
        var guard = new InputGuard(time);
        Assert.IsFalse(guard.IsBlocked);

        guard.Block();
        time.Advance(0.4);
        Assert.IsTrue(guard.IsBlocked);

        guard.Block();
        time.Advance(0.4);
        Assert.IsTrue(guard.IsBlocked);

        time.Advance(0.1);
        Assert.IsFalse(guard.IsBlocked);
    }

    [TestMethod]
    [DataRow(WizardStepState.Todo, false, false, "2단계 루팅, 진행 전")]
    [DataRow(WizardStepState.Todo, true, false, "2단계 루팅, 현재 단계")]
    [DataRow(WizardStepState.Done, true, true, "2단계 루팅, 현재 단계, 완료")]
    [DataRow(WizardStepState.Partial, false, true, "2단계 루팅, 일부 적용")]
    [DataRow(WizardStepState.Skipped, false, false, "2단계 루팅, 건너뜀")]
    [DataRow(WizardStepState.Failed, false, false, "2단계 루팅, 실패")]
    public void Step_name_tells_number_and_state(WizardStepState state, bool isCurrent, bool isChecked, string expected)
    {
        var item = new WizardStepItem(2, "common.wizard.step.root", state);

        Assert.AreEqual(isChecked, item.IsChecked);
        Assert.AreEqual(expected, item.AccessibleName(Shipped.Strings("ko-KR"), isCurrent));
    }

    [TestMethod]
    public void Log_body_is_split_and_translated()
    {
        var strings = Shipped.Strings("ko-KR");

        CollectionAssert.AreEqual(
            new[] { "a", "b" }, LogFormat.Body(new LogLine(LogLineKind.Output, LogLevel.Normal, "a\r\n\r\nb\r\n"), strings).ToArray());
        Assert.IsEmpty(LogFormat.Body(new LogLine(LogLineKind.Output, LogLevel.Normal, " \n"), strings));
        CollectionAssert.AreEqual(
            new[] { "완료" },
            LogFormat.Body(new LogLine(LogLineKind.Verdict, LogLevel.Normal, null, "common.status.done"), strings).ToArray());
    }

    [TestMethod]
    [DataRow("ko-KR", "종료 코드 0")]
    [DataRow("en-US", "Exit code 0")]
    [DataRow("ja-JP", "終了コード 0")]
    public void Exit_code_line_follows_the_language(string locale, string expected)
    {
        var line = ((LogEvent)EngineMessage.Parse(
            """{"type":"log","line":"output","level":"normal","key":"common.log.exitcode","args":{"code":0}}""")!).Line;

        Assert.AreEqual("common.log.prefix.output", LogFormat.PrefixKey(line.Kind));
        CollectionAssert.AreEqual(new[] { expected }, LogFormat.Body(line, Shipped.Strings(locale)).ToArray());

        // 외부 도구가 같은 말을 출력했어도 원문이면 바꾸지 않는다.
        var raw = new LogLine(LogLineKind.Output, LogLevel.Normal, "종료 코드 0");
        CollectionAssert.AreEqual(new[] { "종료 코드 0" }, LogFormat.Body(raw, Shipped.Strings(locale)).ToArray());
    }

    [TestMethod]
    public void Blank_line_separates_commands_and_headings()
    {
        var command = new LogLine(LogLineKind.Command, LogLevel.Normal, "adb devices");
        var output = new LogLine(LogLineKind.Output, LogLevel.Normal, "x");
        var heading = new LogLine(LogLineKind.Heading, LogLevel.Normal, "h");

        Assert.IsFalse(LogFormat.NeedsBlankBefore(null, heading));
        Assert.IsFalse(LogFormat.NeedsBlankBefore(heading, command));
        Assert.IsFalse(LogFormat.NeedsBlankBefore(command, output));
        Assert.IsTrue(LogFormat.NeedsBlankBefore(output, command));
        Assert.IsTrue(LogFormat.NeedsBlankBefore(output, heading));
    }

    [TestMethod]
    public void Message_translates_its_own_values()
    {
        var message = new Message("wizard.deps.body", new Dictionary<string, object> { ["step"] = new Message("common.wizard.step.root") });

        StringAssert.StartsWith(Shipped.Strings("ko-KR").Format(message), "루팅 단계를");
        StringAssert.Contains(Shipped.Strings("en-US").Format(message), "Root");
    }

    [TestMethod]
    [DataRow("ko-KR", "2026.03.04 05:06")]
    [DataRow("en-US", "3/4/2026 05:06")]
    [DataRow("ja-JP", "2026/03/04 05:06")]
    public void Time_follows_the_language(string locale, string expected) =>
        Assert.AreEqual(expected, Shipped.Strings(locale).DateTime(new DateTimeOffset(new DateTime(2026, 3, 4, 5, 6, 0, DateTimeKind.Local))));

    private sealed class ManualTime : TimeProvider
    {
        private long _now = 1000;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => _now;

        public void Advance(double seconds) => _now += (long)(seconds * 1000);
    }
}
