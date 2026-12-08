using System;
using System.Numerics;
using FluentAssertions;
using RobustoClient.UI.ImGui;
using Xunit;

namespace RobustoClient.Tests.UI;

/// <summary>
/// The feedback strip's model: the fade curve, expiry, and the line cap. All of it is plain state, so
/// none needs an ImGui context.
/// </summary>
/// <remarks>
/// The entry list is process-wide static, so every test clears it first and the class shares the
/// collection that serialises process-wide state. It also clears on dispose: a leftover entry makes
/// <c>RobustaImGuiManager.AnyWindowVisible</c> true, which changes the input bridge's behaviour for
/// every test that runs afterwards.
/// </remarks>
[Collection("ProcessWideState")]
public class QuickFeedbackTests : IDisposable
{
    private static readonly Vector4 White = new(1f, 1f, 1f, 1f);
    private readonly bool _originalEnabled = RobustaConfig.QuickFeedbackEnabled;

    public QuickFeedbackTests()
    {
        RobustaConfig.QuickFeedbackEnabled = true;
        QuickFeedback.Clear();
    }

    public void Dispose()
    {
        QuickFeedback.Clear();
        RobustaConfig.QuickFeedbackEnabled = _originalEnabled;
    }

    [Fact]
    public void FadeAlpha_RampsUpHoldsThenRampsDown()
    {
        // 3s life, 0.25s in, 0.5s out: the hold runs from 0.25 to 2.5.
        QuickFeedback.FadeAlpha(0f, 3f, 0.25f, 0.5f).Should().Be(0f);
        QuickFeedback.FadeAlpha(0.125f, 3f, 0.25f, 0.5f).Should().BeApproximately(0.5f, 0.001f);
        QuickFeedback.FadeAlpha(0.25f, 3f, 0.25f, 0.5f).Should().Be(1f);
        QuickFeedback.FadeAlpha(1.5f, 3f, 0.25f, 0.5f).Should().Be(1f);
        QuickFeedback.FadeAlpha(2.75f, 3f, 0.25f, 0.5f).Should().BeApproximately(0.5f, 0.001f);
        QuickFeedback.FadeAlpha(3f, 3f, 0.25f, 0.5f).Should().Be(0f);
    }

    [Fact]
    public void FadeAlpha_ShortLifetimeStillProducesAFullCurve()
    {
        // A lifetime shorter than fadeIn + fadeOut scales both ramps instead of clipping them. The two
        // ramps then meet exactly, so the curve peaks at the crossover and has no hold plateau.
        // 0.4s life with 0.25 + 0.5 ramps scales to 0.1333 in and 0.2667 out.
        QuickFeedback.FadeAlpha(0f, 0.4f, 0.25f, 0.5f).Should().Be(0f);
        QuickFeedback.FadeAlpha(0.1333f, 0.4f, 0.25f, 0.5f).Should().BeApproximately(1f, 0.01f);
        QuickFeedback.FadeAlpha(0.4f, 0.4f, 0.25f, 0.5f).Should().Be(0f);

        // Midway through the fade-out, so the label is still visible rather than never appearing.
        QuickFeedback.FadeAlpha(0.2f, 0.4f, 0.25f, 0.5f).Should().BeApproximately(0.75f, 0.01f);
    }

    [Fact]
    public void FadeAlpha_ZeroLifetimeIsTransparent()
    {
        QuickFeedback.FadeAlpha(0f, 0f, 0.25f, 0.5f).Should().Be(0f);
    }

    [Fact]
    public void CreateText_AddsATransientLabel()
    {
        QuickFeedback.CreateText("hello", White);

        QuickFeedback.Count.Should().Be(1);
        QuickFeedback.HasContent.Should().BeTrue();
    }

    [Fact]
    public void CreateText_IgnoresEmptyText()
    {
        QuickFeedback.CreateText("", White);

        QuickFeedback.Count.Should().Be(0);
        QuickFeedback.HasContent.Should().BeFalse();
    }

    [Fact]
    public void Toggle_FormatsTheStateIntoTheLabel()
    {
        QuickFeedback.Toggle("ESP", true);
        QuickFeedback.TextAt(0).Should().Be("ESP enabled");

        QuickFeedback.Clear();
        QuickFeedback.Toggle("ESP", false);
        QuickFeedback.TextAt(0).Should().Be("ESP disabled");
    }

    [Fact]
    public void Cap_DropsTheOldestLabel()
    {
        // Ten lines fit, so a burst of chatter keeps only the newest ten.
        for (int i = 0; i < 20; i++)
            QuickFeedback.CreateText($"message {i}", White);

        QuickFeedback.Count.Should().Be(10);
        QuickFeedback.TextAt(0).Should().Be("message 10");
        QuickFeedback.TextAt(9).Should().Be("message 19");
    }

    [Fact]
    public void CreateText_WhenDisabled_AddsNothing()
    {
        RobustaConfig.QuickFeedbackEnabled = false;

        QuickFeedback.CreateText("hello", White);
        QuickFeedback.Toggle("ESP", true);

        QuickFeedback.Count.Should().Be(0);
        QuickFeedback.HasContent.Should().BeFalse();
    }

    [Fact]
    public void HasContent_WhenDisabledWithBufferedEntries_IsFalse()
    {
        QuickFeedback.CreateText("hello", White);
        QuickFeedback.HasContent.Should().BeTrue();

        RobustaConfig.QuickFeedbackEnabled = false;

        QuickFeedback.HasContent.Should().BeFalse();
    }
}
