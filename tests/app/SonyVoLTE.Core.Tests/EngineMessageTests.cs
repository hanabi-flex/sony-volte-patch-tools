using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class EngineMessageTests
{
    [TestMethod]
    [DataRow("")]
    [DataRow("Traceback (most recent call last):")]
    [DataRow("[]")]
    [DataRow("null")]
    [DataRow("""{"type":"later-event"}""")]
    [DataRow("""{"type":"step","phase":"start"}""")]
    [DataRow("""{"type":"result","exitCode":"0"}""")]
    [DataRow("""{"type":"result"}""")]
    public void Unknown_or_broken_lines_are_ignored(string line) => Assert.IsNull(EngineMessage.Parse(line));

    [TestMethod]
    public void Log_keeps_text_or_key_and_args()
    {
        var output = (LogEvent)EngineMessage.Parse("""{"type":"log","line":"output","level":"warning","text":"a [b]"}""")!;
        Assert.AreEqual(LogLineKind.Output, output.Line.Kind);
        Assert.AreEqual(LogLevel.Warning, output.Line.Level);
        Assert.AreEqual("a [b]", output.Line.Text);

        var verdict = (LogEvent)EngineMessage.Parse(
            """{"type":"log","line":"verdict","level":"error","key":"common.log.verdict.exitcode","args":{"code":1,"none":null}}""")!;
        Assert.IsNull(verdict.Line.Text);
        Assert.AreEqual("common.log.verdict.exitcode", verdict.Line.Key);
        Assert.AreEqual("1", verdict.Line.Args!["code"]);
        Assert.IsFalse(verdict.Line.Args.ContainsKey("none"));
    }

    [TestMethod]
    public void Result_reads_common_fields_items_and_data()
    {
        var result = ((ResultEvent)EngineMessage.Parse("""
            {"type":"result","command":"run flash","exitCode":2,"reason":"timeout","args":{"code":7},"cancelRequested":true,
             "historyId":"h1","warnings":["history-unsaved"],"data":{"port":"open"},
             "items":[{"id":"a","status":"done"},{"id":"b","status":"unknown","reason":"timeout","slot":2}]}
            """)!).Result;

        Assert.AreEqual(EngineExit.Partial, result.Exit);
        Assert.AreEqual("timeout", result.Reason);
        Assert.AreEqual("7", result.Args["code"]);
        Assert.IsTrue(result.CancelRequested);
        Assert.AreEqual("h1", result.HistoryId);
        Assert.IsTrue(result.HasWarning("history-unsaved"));
        Assert.AreEqual("open", result.Data.GetProperty("port").GetString());
        Assert.AreEqual("unknown", result.Items[1].Status);
        Assert.AreEqual(2, result.Items[1].Data.GetProperty("slot").GetInt32());
    }

    [TestMethod]
    public void Messages_to_the_engine_are_single_json_lines()
    {
        Assert.AreEqual("""{"type":"cancel"}""", EngineMessage.Cancel);
        Assert.AreEqual("""{"type":"action-done","action":"magisk-patch"}""", EngineMessage.ActionDone("magisk-patch"));
        Assert.AreEqual("""{"type":"unlock-code","code":"\n"}""", EngineMessage.UnlockCode("\n"));
    }

    [TestMethod]
    public void History_arguments_come_before_values()
    {
        var command = EngineCommand.Run("run flash", "--serial=S1") with
        {
            History = new HistoryArguments("unroot", "wizard", "h1", "g1", ["common.note"]),
        };

        CollectionAssert.AreEqual(
            new[]
            {
                "run", "flash", "--events", "--task=unroot", "--source=wizard", "--history=h1", "--group=g1",
                "--note=common.note", "--serial=S1",
            },
            command.ToArguments().ToArray());
    }
}
