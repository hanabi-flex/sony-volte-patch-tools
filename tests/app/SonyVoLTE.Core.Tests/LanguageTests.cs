using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class LanguageTests
{
    private string _folder = null!;

    [TestInitialize]
    public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("sonyvolte-lang-").FullName;

    [TestCleanup]
    public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    public void Languages_put_built_in_first_then_added_by_name()
    {
        AddBuiltIn();
        Add("fr-FR", "Français");
        Add("de-DE", "Deutsch");

        CollectionAssert.AreEqual(
            new[] { "ko-KR", "en-US", "ja-JP", "de-DE", "fr-FR" },
            LanguageCatalog.Load(_folder).Languages.Select(file => file.Locale).ToArray());
    }

    [TestMethod]
    [DataRow("broken.json", "{ not json")]
    [DataRow("fr-FR.json", """{"formatVersion":2,"locale":"fr-FR","displayName":"Français","strings":{}}""")]
    [DataRow("fr-FR.json", """{"formatVersion":"1","locale":"fr-FR","displayName":"Français","strings":{}}""")]
    [DataRow("fr-FR.json", """{"formatVersion":1,"locale":"fr-CA","displayName":"Français","strings":{}}""")]
    [DataRow("fr-FR.json", """{"formatVersion":1,"locale":"fr-FR","displayName":" ","strings":{}}""")]
    [DataRow("fr-FR.json", """{"formatVersion":1,"locale":"fr-FR","displayName":"Français"}""")]
    [DataRow("fr-FR.json", """{"formatVersion":1,"locale":"fr-FR","displayName":"Français","strings":[]}""")]
    [DataRow("my_words.json", """{"formatVersion":1,"locale":"my_words","displayName":"X","strings":{}}""")]
    [DataRow("fr-FR.json", "[]")]
    public void Invalid_file_is_left_out(string name, string content)
    {
        AddBuiltIn();
        File.WriteAllText(Path.Combine(_folder, name), content);

        Assert.HasCount(3, LanguageCatalog.Load(_folder).Languages);
    }

    [TestMethod]
    [DataRow("ko-KR", "ko-KR")]
    [DataRow("ko", "ko-KR")]
    [DataRow("en-GB", "en-US")]
    [DataRow("ja", "ja-JP")]
    [DataRow("fr-CA", "fr-FR")]
    [DataRow("zh-TW", "zh-Hant")]
    [DataRow("de-DE", "en-US")]
    public void System_language_uses_closest_match_then_english(string system, string expected)
    {
        AddBuiltIn();
        Add("fr-FR", "Français");
        Add("zh-Hans", "简体中文");
        Add("zh-Hant", "繁體中文");

        Assert.AreEqual(expected, LanguageCatalog.Load(_folder).ResolveSystem(CultureInfo.GetCultureInfo(system))?.Locale);
    }

    [TestMethod]
    [DataRow(0L, "0 B")]
    [DataRow(1023L, "1023 B")]
    [DataRow(1536L, "1.5 KB")]
    [DataRow(1048575L, "1.0 MB")]
    [DataRow(100663296L, "96.0 MB")]
    [DataRow(3221225472L, "3.0 GB")]
    public void Size_uses_one_decimal(long bytes, string expected) => Assert.AreEqual(expected, Strings.Size(bytes));

    [TestMethod]
    [DataRow(0.4, "0초")]
    [DataRow(59.9, "59초")]
    [DataRow(102, "1분 42초")]
    [DataRow(3600, "1시간 0분")]
    [DataRow(93784, "26시간 3분")]
    public void Duration_uses_two_largest_units(double seconds, string expected)
    {
        Add(
            "ko-KR",
            "한국어",
            ("history.duration.seconds", "{seconds}초"),
            ("history.duration.minutes", "{minutes}분 {seconds}초"),
            ("history.duration.hours", "{hours}시간 {minutes}분"));

        Assert.AreEqual(expected, Create("ko-KR").Duration(TimeSpan.FromSeconds(seconds)));
    }

    [TestMethod]
    public void Missing_key_and_wrong_placeholder_show_english()
    {
        Add("en-US", "English", ("a", "A"), ("b", "Version {version}"), ("c", "{current} of {total}"));
        Add("ko-KR", "한국어", ("b", "버전 {0}"), ("c", "{total} 중 {current}"));

        var strings = Create("ko-KR");

        Assert.AreEqual("A", strings.Get("a"));
        Assert.AreEqual("Version {version}", strings.Get("b"));
        Assert.AreEqual("Version 1.2", strings.Format("b", "version", "1.2"));
        Assert.AreEqual("9 중 3", strings.Format("c", new Dictionary<string, object> { ["current"] = "3", ["total"] = "9" }));
        Assert.AreEqual("not.there", strings.Get("not.there"));
    }

    [TestMethod]
    public void Blank_text_shows_english()
    {
        Add("en-US", "English", ("a", "A"), ("b", "B"), ("c", "Version {version}"));
        Add("ko-KR", "한국어", ("a", ""), ("b", " \n\u00a0"), ("c", ""), ("d", ""));

        var strings = Create("ko-KR");

        Assert.AreEqual("A", strings.Get("a"));
        Assert.AreEqual("B", strings.Get("b"));
        Assert.AreEqual("Version 1.2", strings.Format("c", "version", "1.2"));
        Assert.AreEqual("d", strings.Get("d"));
    }

    [TestMethod]
    public void Placeholder_value_is_not_expanded_again()
    {
        Add("en-US", "English", ("a", "{name}: {path}"));

        var text = Create("en-US").Format("a", new Dictionary<string, object> { ["name"] = "{path}", ["path"] = @"C:\x" });

        Assert.AreEqual(@"{path}: C:\x", text);
    }

    [TestMethod]
    public void Changing_language_notifies_all_bindings()
    {
        Add("en-US", "English", ("a", "A"));
        Add("ko-KR", "한국어", ("a", "가"));
        var strings = Create(Strings.SystemLanguage);
        var names = new List<string?>();
        strings.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        strings.SetLanguage("en-US");

        CollectionAssert.AreEqual(new[] { string.Empty }, names);
        Assert.AreEqual("A", strings.Get("a"));
        Assert.AreEqual("en-US", strings.Locale);
    }

    [TestMethod]
    public void Removed_language_falls_back_to_system()
    {
        AddBuiltIn();

        var strings = Create("fr-FR");

        Assert.AreEqual(Strings.SystemLanguage, strings.Language);
        Assert.AreEqual("ko-KR", strings.Locale);
    }

    [TestMethod]
    public void Missing_folder_does_not_throw()
    {
        var strings = new Strings(LanguageCatalog.Load(Path.Combine(_folder, "none")), CultureInfo.GetCultureInfo("ko-KR"), "ko-KR");

        Assert.AreEqual("a", strings.Get("a"));
    }

    [TestMethod]
    public async Task Home_view_model_switches_language_and_saves_it()
    {
        Add("en-US", "English", ("home.language.system", "System language"));
        Add("ko-KR", "한국어", ("home.language.system", "시스템 언어"));
        var strings = Create(Strings.SystemLanguage);
        List<string> saved = [];
        var engine = new EngineClient(new ScriptedEngine(session =>
        {
            saved.Add(string.Join(' ', session.Arguments));
            session.Result(0);
            return Task.CompletedTask;
        }));
        var settings = new SettingsStore(AppSettings.Load(_folder), engine);
        var home = new HomePageViewModel(strings, settings, "1.0");
        Assert.AreEqual("시스템 언어", home.SelectedLanguage.DisplayName);

        home.SelectedLanguage = home.Languages.Single(item => item.Language == "en-US");

        Assert.AreEqual("en-US", strings.Language);
        Assert.AreEqual("System language", home.Languages[0].DisplayName);
        Assert.AreEqual("en-US", settings.Get("language"));
        await settings.Saving;
        StringAssert.Contains(saved.Single(), "language en-US");
    }

    /// <summary>배포할 언어 파일은 키와 자리 표시자가 모두 같아야 한다.</summary>
    [TestMethod]
    public void Shipped_files_have_same_keys_and_placeholders()
    {
        var languages = LanguageCatalog.Load(Path.Combine(AppContext.BaseDirectory, "lang")).Languages;
        CollectionAssert.AreEqual(new[] { "ko-KR", "en-US", "ja-JP" }, languages.Select(file => file.Locale).ToArray());

        var english = languages.Single(file => file.Locale == "en-US").Strings;
        foreach (var file in languages)
        {
            CollectionAssert.AreEquivalent(english.Keys.ToArray(), file.Strings.Keys.ToArray(), file.Locale);
            foreach (var (key, text) in file.Strings)
            {
                Assert.AreEqual(Placeholders(english[key]), Placeholders(text), $"{file.Locale} {key}");
                Assert.AreEqual(english[key].Count(c => c == '\n'), text.Count(c => c == '\n'), $"{file.Locale} {key} 줄바꿈");
            }
        }
    }

    private static string Placeholders(string text) =>
        string.Join(',', Regex.Matches(text, @"\{[^{}]*\}").Select(match => match.Value).Distinct().Order());

    private Strings Create(string language) =>
        new(LanguageCatalog.Load(_folder), CultureInfo.GetCultureInfo("ko-KR"), language);

    private void AddBuiltIn()
    {
        Add("ja-JP", "日本語");
        Add("en-US", "English");
        Add("ko-KR", "한국어");
    }

    private void Add(string locale, string displayName, params (string Key, string Text)[] strings) =>
        File.WriteAllText(
            Path.Combine(_folder, locale + ".json"),
            JsonSerializer.Serialize(new
            {
                formatVersion = 1,
                locale,
                displayName,
                strings = strings.ToDictionary(entry => entry.Key, entry => entry.Text),
            }));
}
