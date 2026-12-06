using KeySwitch.Core.Correction;
using KeySwitch.Core.Detect;
using KeySwitch.Core.Engine;
using KeySwitch.Core.Input;
using KeySwitch.Core.Layout;
using KeySwitch.Core.PostProcess;
using KeySwitch.Hooks;
using KeySwitch.Tests.TestSupport;
using Xunit;

namespace KeySwitch.Tests;

/// <summary>
/// Принудительная конвертация по двойному тапу Shift: детектор слово оставил,
/// а пользователь знает, что раскладка не та.
/// </summary>
public class ForceConvertTests
{
    private static CorrectionEngine CreateEngine(DetectionSettings? settings = null)
    {
        settings ??= TestEnvironment.DefaultSettings();
        return new CorrectionEngine(
            TestEnvironment.CreateDetector(settings),
            settings,
            new FakeLearningStore(),
            new FakeExceptionPolicy(),
            new PostProcessorPipeline(Array.Empty<IPostProcessor>()));
    }

    private static void Type(CorrectionEngine engine, string text, string layoutId)
    {
        foreach (var ch in text)
        {
            engine.AppendChar(new KeyStroke(0x41, false, false), ch, layoutId);
        }
    }

    [Fact]
    public void CompleteWord_CorrectLayout_ClearsUndo()
    {
        var engine = CreateEngine();

        Type(engine, "ghbdtn", LayoutCatalog.EnUsId);
        Assert.True(engine.CompleteWord(null, terminatorAlreadyTyped: false).HasPlan);
        Assert.True(engine.CanUndo);

        // Следующее слово детектор оставил — отменять больше нечего.
        Type(engine, "hello", LayoutCatalog.EnUsId);
        var kept = engine.CompleteWord(' ', terminatorAlreadyTyped: true);

        Assert.Null(kept.Plan);
        Assert.False(engine.CanUndo);
    }

    [Fact]
    public void ForceConvert_WordKeptByDetector_ConvertsAnyway()
    {
        var engine = CreateEngine();

        Type(engine, "hello", LayoutCatalog.EnUsId);
        var kept = engine.CompleteWord(' ', terminatorAlreadyTyped: true);
        Assert.Null(kept.Plan);

        var forced = engine.ForceConvert();

        Assert.True(forced.HasPlan);
        var plan = forced.Plan!;
        Assert.Equal(CorrectionKind.LayoutSwitch, plan.Kind);
        Assert.Equal("hello", plan.OriginalText);
        Assert.Equal("руддщ", plan.ReplacementText);
        Assert.Equal(6, plan.DeleteCount);
        Assert.Equal(' ', plan.Terminator);
        Assert.Equal("руддщ ", plan.TextToType);
        Assert.Equal(LayoutCatalog.EnUsId, plan.SourceLayoutId);
        Assert.Equal(LayoutCatalog.RuRuId, plan.TargetLayoutId);
        Assert.Equal(1.0, plan.Confidence);
        Assert.Contains("принудительно", plan.Reason);
        Assert.True(engine.CanUndo);
    }

    [Fact]
    public void ForceConvert_CurrentBuffer_ConvertsWithoutTerminator()
    {
        var engine = CreateEngine();

        Type(engine, "hello", LayoutCatalog.EnUsId);
        var forced = engine.ForceConvert();

        Assert.True(forced.HasPlan);
        var plan = forced.Plan!;
        Assert.Equal("руддщ", plan.ReplacementText);
        Assert.Equal(5, plan.DeleteCount);
        Assert.Null(plan.Terminator);
        Assert.Equal("руддщ", plan.TextToType);
        Assert.Equal("hello", engine.LastWord!.Text);
    }

    [Theory]
    [InlineData(LayoutCatalog.RuRuId, "ащт1", "fon1")]
    [InlineData(LayoutCatalog.EnUsId, "fon1", "ащт1")]
    public void ForceConvert_PhysicalNumberKey_PreservesTheDigit(string layoutId, string original, string expected)
    {
        var engine = CreateEngine();
        var layout = LayoutCatalog.TryGet(layoutId)!;
        foreach (int key in "FON1")
        {
            Assert.True(layout.TryMap(key, shift: false, out char character));
            engine.AppendChar(new KeyStroke(key, false, false), character, layoutId);
        }

        var plan = Assert.IsType<CorrectionPlan>(engine.ForceConvert().Plan);
        Assert.Equal(expected, plan.TextToType);
        Assert.Equal(original, plan.OriginalText);
        Assert.Equal(4, plan.DeleteCount);
        Assert.True(engine.TryUndo(out var undo));
        Assert.Equal(original, undo!.TextToType);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    [InlineData(false, 2)]
    public void ForceConvert_PreservesAllSpacesWithoutLeavingOriginalPrefix(bool automatic, int spaces)
    {
        var settings = TestEnvironment.DefaultSettings();
        settings.ConfidenceThreshold = 100;
        var engine = CreateEngine(settings);
        Type(engine, "пфьу", LayoutCatalog.RuRuId);
        for (int i = 0; i < spaces; i++)
            Assert.False(engine.CompleteWord(' ', terminatorAlreadyTyped: true, automaticInput: automatic).HasPlan);

        const string beforeWord = "text: ";
        string suffix = new(' ', spaces);
        string field = beforeWord + "пфьу" + suffix;
        var plan = Assert.IsType<CorrectionPlan>(engine.ForceConvert().Plan);
        field = field[..^plan.DeleteCount] + plan.TextToType;
        Assert.Equal(beforeWord + "game" + suffix, field);

        Assert.True(engine.TryUndo(out var undo));
        field = field[..^undo!.DeleteCount] + undo.TextToType;
        Assert.Equal(beforeWord + "пфьу" + suffix, field);
    }

    [Fact]
    public void TryUndo_KeepsSpacesTypedAfterAutomaticCorrection()
    {
        var engine = CreateEngine();
        Type(engine, "ghbdtn", LayoutCatalog.EnUsId);
        var plan = Assert.IsType<CorrectionPlan>(engine.CompleteWord(' ', terminatorAlreadyTyped: true).Plan);
        Assert.False(engine.CompleteWord(' ', terminatorAlreadyTyped: true).HasPlan);

        Assert.True(engine.TryUndo(out var undo));
        Assert.Equal(plan.ReplacementText.Length + 2, undo!.DeleteCount);
        Assert.Equal("ghbdtn  ", undo.TextToType);
    }

    [Fact]
    public void ForceConvert_ShortWord_IgnoresMinimumLength()
    {
        var settings = TestEnvironment.DefaultSettings();
        settings.MinWordLength = 4;
        var engine = CreateEngine(settings);

        // Пользователь нажал двойной Shift осознанно — минимальная длина не помеха.
        Type(engine, "abc", LayoutCatalog.EnUsId);
        var forced = engine.ForceConvert();

        Assert.True(forced.HasPlan);
        Assert.Equal("фис", forced.Plan!.ReplacementText);
        Assert.Equal(3, forced.Plan.DeleteCount);
        Assert.True(engine.CanUndo);
    }

    [Fact]
    public void ForceConvert_SingleLetter_ConvertsAnyway()
    {
        var engine = CreateEngine();

        Type(engine, "b", LayoutCatalog.EnUsId);
        var forced = engine.ForceConvert();

        Assert.True(forced.HasPlan);
        Assert.Equal("и", forced.Plan!.ReplacementText);
        Assert.Equal(1, forced.Plan.DeleteCount);
    }

    [Fact]
    public void ForceConvert_NoWord_ReturnsEmpty()
    {
        var engine = CreateEngine();

        var forced = engine.ForceConvert();

        Assert.False(forced.HasPlan);
        Assert.Null(forced.Word);
    }

    [Fact]
    public void ForceConvert_ThenUndo_RestoresOriginal()
    {
        var engine = CreateEngine();

        Type(engine, "hello", LayoutCatalog.EnUsId);
        engine.CompleteWord(' ', terminatorAlreadyTyped: true);
        engine.ForceConvert();

        Assert.True(engine.TryUndo(out var undo));
        Assert.NotNull(undo);
        Assert.Equal("руддщ", undo!.CurrentText);
        Assert.Equal("hello", undo.RestoreText);
        Assert.Equal(6, undo.DeleteCount);
        Assert.Equal(LayoutCatalog.RuRuId, undo.CurrentLayoutId);
        Assert.Equal(LayoutCatalog.EnUsId, undo.RestoreLayoutId);
        Assert.Equal(' ', undo.Terminator);
        Assert.False(engine.CanUndo);
    }

    [Fact]
    public void ForceConvert_SecondTime_TogglesBack()
    {
        var engine = CreateEngine();

        Type(engine, "hello", LayoutCatalog.EnUsId);
        engine.CompleteWord(' ', terminatorAlreadyTyped: true);

        var first = engine.ForceConvert();
        Assert.Equal("руддщ", first.Plan!.ReplacementText);

        // Второй двойной Shift — обратно, потому что после первого есть что отменять.
        Assert.True(engine.TryUndo(out var undo));
        Assert.Equal("hello", undo!.RestoreText);
    }

    [Fact]
    public void Detector_ForceConvert_IgnoresThresholdAndMinimumLength()
    {
        var settings = TestEnvironment.DefaultSettings();
        settings.MinWordLength = 4;
        var detector = TestEnvironment.CreateDetector(settings);
        var en = LayoutCatalog.TryGet(LayoutCatalog.EnUsId)!;
        var ru = LayoutCatalog.TryGet(LayoutCatalog.RuRuId)!;

        // «hello» детектор оставляет: слово есть в английском словаре.
        Assert.False(detector.Decide("hello", en).Convert);

        var forced = detector.ForceConvert("hello", en);
        Assert.True(forced.Convert);
        Assert.Equal("руддщ", forced.ConvertedText);
        Assert.Equal(LayoutCatalog.RuRuId, forced.TargetLayoutId);

        var shortWord = detector.ForceConvert("ab", en);
        Assert.True(shortWord.Convert);
        Assert.Equal("фи", shortWord.ConvertedText);

        // Обратное направление тоже работает.
        var back = detector.ForceConvert("руддщ", ru);
        Assert.True(back.Convert);
        Assert.Equal("hello", back.ConvertedText);
    }

    [Theory]
    [InlineData("ЬФП", "MAG")]
    [InlineData("ьфп", "mag")]
    public void ForceConvert_AfterContextReset_DoesNotConcatenatePreviousUnfinishedWord(string typed, string expected)
    {
        var engine = CreateEngine();

        // Регрессия: пользователь набрал «графикой» без пробела/Enter, кликнул мышью
        // в другое поле/кнопку, затем набрал «ьфп»/«ЬФП» и нажал двойной Shift.
        Type(engine, "графикой", LayoutCatalog.RuRuId);
        engine.Reset(forgetLastWord: true);
        Type(engine, typed, LayoutCatalog.RuRuId);

        var forced = engine.ForceConvert();

        Assert.True(forced.HasPlan);
        var plan = forced.Plan!;
        Assert.Equal(typed, plan.OriginalText);
        Assert.Equal(expected, plan.ReplacementText);
        Assert.Equal(typed.Length, plan.DeleteCount);
    }

    [Fact]
    public void ForceConvert_AfterContextResetWithoutNewTyping_ReturnsEmpty()
    {
        var engine = CreateEngine();

        Type(engine, "графикой", LayoutCatalog.RuRuId);
        engine.CompleteWord(' ', terminatorAlreadyTyped: true);
        engine.Reset(forgetLastWord: true);

        var forced = engine.ForceConvert();

        Assert.False(forced.HasPlan);
        Assert.Null(forced.Word);
    }

    [Theory]
    [InlineData(0x0201u, true)]  // WM_LBUTTONDOWN
    [InlineData(0x0204u, true)]  // WM_RBUTTONDOWN
    [InlineData(0x0207u, true)]  // WM_MBUTTONDOWN
    [InlineData(0x020Bu, true)]  // WM_XBUTTONDOWN
    [InlineData(0x0200u, false)] // WM_MOUSEMOVE
    [InlineData(0x0202u, false)] // WM_LBUTTONUP
    [InlineData(0x0205u, false)] // WM_RBUTTONUP
    [InlineData(0x0208u, false)] // WM_MBUTTONUP
    [InlineData(0x020Au, false)] // WM_MOUSEWHEEL
    [InlineData(0x020Cu, false)] // WM_XBUTTONUP
    [InlineData(0x020Eu, false)] // WM_MOUSEHWHEEL
    public void KeyboardHook_IsPointerResetMessage_MatchesOnlyButtonDown(uint message, bool expected)
        => Assert.Equal(expected, KeyboardHook.IsPointerResetMessage(message));
}
