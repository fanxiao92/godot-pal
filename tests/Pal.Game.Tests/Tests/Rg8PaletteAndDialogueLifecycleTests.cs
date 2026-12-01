using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Cutscene;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Cutscene;
using Pal.Game.Dialogue;
using Pal.Game.Profiles;
using Pal.Game.Rendering;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-B4 (#345, #324 R5-R7) headless integration tests verifying:
/// - R5: PalIndexedTextureFactory.UpdateRg8FromIndices &amp; PalCutscenePlayer reuse the exact byte[] and Image across frames
///   while preserving pixel indices, dimensions, and transparency (alpha == 0 -> G == 0).
/// - R6: NativeWorldManifest.LoadPaletteRgb caches PaletteRgb[256] by (paletteId, night) with defensive copies
///   and accurate PaletteLoadDiskCount / PaletteCacheHitCount counters across day/night switches and fades.
/// - R7: Main.World unbinds PalDialogueDisplay events on ReleaseWorld and fires each callback exactly once across reloads.</summary>
[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("MultiScene")]
public class Rg8PaletteAndDialogueLifecycleTests
{
    [TestCase(Timeout = 20000)]
    public void UpdateRg8_reuses_buffer_and_image_preserving_pixels_dimensions_and_transparency()
    {
        const int width = IndexedCanvas64K.Width;
        const int height = IndexedCanvas64K.Height;
        const int pixelCount = width * height;

        byte[] initialIndices = new byte[pixelCount];
        var texture = PalIndexedTextureFactory.CreateRg8FromIndices(width, height, initialIndices);

        byte[]? rgBuffer = null;
        Image? scratchImage = null;

        // Frame 1: mixed palette indices and explicit alpha (even pixels opaque 255, odd pixels transparent 0)
        byte[] frame1Indices = new byte[pixelCount];
        byte[] frame1Alpha = new byte[pixelCount];
        for (int i = 0; i < pixelCount; i++)
        {
            frame1Indices[i] = (byte)((i * 7 + 13) & 0xFF);
            frame1Alpha[i] = (i & 1) == 0 ? (byte)255 : (byte)0;
        }

        PalIndexedTextureFactory.UpdateRg8FromIndices(texture, width, height, frame1Indices, frame1Alpha, ref rgBuffer, ref scratchImage);
        byte[]? bufAfter1 = rgBuffer;
        Image? imgAfter1 = scratchImage;
        AssertThat(bufAfter1).IsNotNull();
        AssertThat(imgAfter1).IsNotNull();
        AssertThat(bufAfter1!.Length).IsEqual(pixelCount * 2);

        VerifyRg8Image(scratchImage!, texture, width, height, frame1Indices, frame1Alpha);

        // Frame 2: different indices and inverted transparency mask -> must reuse exact same byte[] and Image
        byte[] frame2Indices = new byte[pixelCount];
        byte[] frame2Alpha = new byte[pixelCount];
        for (int i = 0; i < pixelCount; i++)
        {
            frame2Indices[i] = (byte)((i * 11 + 5) & 0xFF);
            frame2Alpha[i] = (i & 1) == 0 ? (byte)0 : (byte)255;
        }

        PalIndexedTextureFactory.UpdateRg8FromIndices(texture, width, height, frame2Indices, frame2Alpha, ref rgBuffer, ref scratchImage);
        AssertThat(ReferenceEquals(bufAfter1, rgBuffer)).IsTrue();
        AssertThat(ReferenceEquals(imgAfter1, scratchImage)).IsTrue();
        VerifyRg8Image(scratchImage!, texture, width, height, frame2Indices, frame2Alpha);

        // Frame 3: opaque update (empty alpha -> G == 255 for every pixel) -> still reuses exact same byte[] and Image
        byte[] frame3Indices = new byte[pixelCount];
        for (int i = 0; i < pixelCount; i++)
            frame3Indices[i] = (byte)((255 - i) & 0xFF);

        PalIndexedTextureFactory.UpdateRg8FromIndices(texture, width, height, frame3Indices, ReadOnlySpan<byte>.Empty, ref rgBuffer, ref scratchImage);
        AssertThat(ReferenceEquals(bufAfter1, rgBuffer)).IsTrue();
        AssertThat(ReferenceEquals(imgAfter1, scratchImage)).IsTrue();
        VerifyRg8Image(scratchImage!, texture, width, height, frame3Indices, ReadOnlySpan<byte>.Empty);

        // PalCutscenePlayer consecutive 320x200 frame presentations also reuse exact same RG8 byte[] and Image
        var compositor = new PalOffscreenCompositor();
        using var player = new PalCutscenePlayer(compositor);
        try
        {
            player.PresentIndices(frame1Indices);
            byte[]? playerBuf1 = player.CanvasRg8Buffer;
            Image? playerImg1 = player.CanvasRg8Image;
            AssertThat(playerBuf1).IsNotNull();
            AssertThat(playerImg1).IsNotNull();
            AssertThat(playerBuf1![0]).IsEqual(frame1Indices[0]);
            AssertThat(playerBuf1[1]).IsEqual((byte)255);

            player.PresentIndices(frame2Indices);
            AssertThat(ReferenceEquals(playerBuf1, player.CanvasRg8Buffer)).IsTrue();
            AssertThat(ReferenceEquals(playerImg1, player.CanvasRg8Image)).IsTrue();
            AssertThat(player.CanvasRg8Buffer![0]).IsEqual(frame2Indices[0]);
            AssertThat(player.CanvasRg8Buffer[1]).IsEqual((byte)255);

            player.PresentIndices(frame3Indices);
            AssertThat(ReferenceEquals(playerBuf1, player.CanvasRg8Buffer)).IsTrue();
            AssertThat(ReferenceEquals(playerImg1, player.CanvasRg8Image)).IsTrue();
            AssertThat(player.CanvasRg8Buffer![0]).IsEqual(frame3Indices[0]);
        }
        finally
        {
            compositor.Free();
        }
    }

    [TestCase(Timeout = 20000)]
    public void NativeWorldManifest_LoadPaletteRgb_caches_by_paletteId_and_night_with_defensive_copies()
    {
        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(
            scene1OnEnter: 0, scene1OnTeleport: 0,
            scene2OnEnter: 0, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0,
            obj1Trigger: 0, obj4Trigger: 0,
            commandsJson: """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""");

        var manifest = NativeWorldManifest.Load(fixture.ManifestUri);
        AssertThat(manifest.PaletteLoadDiskCount).IsEqual(0);
        AssertThat(manifest.PaletteCacheHitCount).IsEqual(0);

        // First day load hits disk once
        PaletteRgb[] day1 = manifest.LoadPaletteRgb(0, night: false);
        AssertThat(manifest.PaletteLoadDiskCount).IsEqual(1);
        AssertThat(manifest.PaletteCacheHitCount).IsEqual(0);
        AssertThat(day1.Length).IsEqual(256);
        PaletteRgb expectedDay5 = day1[5];
        AssertThat(expectedDay5).IsEqual(new PaletteRgb(15, 40, 80));

        // Mutating the returned array must NOT corrupt the cached palette
        day1[5] = new PaletteRgb(255, 255, 255);

        // Second day load hits cache and returns uncorrupted defensive copy
        PaletteRgb[] day2 = manifest.LoadPaletteRgb(0, night: false);
        AssertThat(manifest.PaletteLoadDiskCount).IsEqual(1);
        AssertThat(manifest.PaletteCacheHitCount).IsEqual(1);
        AssertThat(ReferenceEquals(day1, day2)).IsFalse();
        AssertThat(day2[5]).IsEqual(expectedDay5);

        // Switching to night loads night palette once from disk
        PaletteRgb[] night1 = manifest.LoadPaletteRgb(0, night: true);
        AssertThat(manifest.PaletteLoadDiskCount).IsEqual(2);
        AssertThat(manifest.PaletteCacheHitCount).IsEqual(1);
        PaletteRgb expectedNight5 = night1[5];
        AssertThat(expectedNight5).IsEqual(new PaletteRgb(10, 15, 40));

        // Repeated night load & LoadPaletteColors(day) both hit cache
        PaletteRgb[] night2 = manifest.LoadPaletteRgb(0, night: true);
        Color[] dayColors = manifest.LoadPaletteColors(0, night: false);
        AssertThat(manifest.PaletteLoadDiskCount).IsEqual(2);
        AssertThat(manifest.PaletteCacheHitCount).IsEqual(3);
        AssertThat(night2[5]).IsEqual(expectedNight5);
        AssertThat(dayColors[5].R).IsEqualApprox(expectedDay5.R / 255f, 0.002f);
        AssertThat(dayColors[5].G).IsEqualApprox(expectedDay5.G / 255f, 0.002f);
        AssertThat(dayColors[5].B).IsEqualApprox(expectedDay5.B / 255f, 0.002f);

        // Running a ScreenTransitionSession fade between cached day and night palettes produces exact endpoint colors
        var fadeSpec = new ScreenTransitionSpec(ScreenTransitionKind.FadeIn, StepCount: 16, StepIntervalMs: 10, PaletteId: 0, TargetNightPalette: true);
        var session = ScreenTransitionSession.Start(fadeSpec, manifest.LoadPaletteRgb(0, night: false), manifest.LoadPaletteRgb(0, night: true));
        AssertThat(manifest.PaletteLoadDiskCount).IsEqual(2);
        AssertThat(manifest.PaletteCacheHitCount).IsEqual(5);

        int guard = 0;
        while (!session.IsCompleted && guard++ < 200)
            session.Advance(10);
        AssertThat(session.IsCompleted).IsTrue();
        AssertThat(session.CurrentPalette[5]).IsEqual(expectedNight5);
        // Cached day and night entries remain untouched after fade
        AssertThat(manifest.LoadPaletteRgb(0, night: false)[5]).IsEqual(expectedDay5);
        AssertThat(manifest.LoadPaletteRgb(0, night: true)[5]).IsEqual(expectedNight5);
        AssertThat(manifest.PaletteLoadDiskCount).IsEqual(2);
    }

    [TestCase(Timeout = 60000)]
    public async Task Main_world_dialogue_events_unbind_on_ReleaseWorld_and_fire_once_across_reloads()
    {
        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(
            scene1OnEnter: 0, scene1OnTeleport: 0,
            scene2OnEnter: 0, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0,
            obj1Trigger: 0, obj4Trigger: 0,
            commandsJson: """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""");

        string dialogueDirUri = fixture.RootUri + "/Dialogue";
        var (language, font, portrait, prompts) = BuildSyntheticDialogueResources(dialogueDirUri);
        string saveRoot = "user://m10-b4-dialogue-unbind-" + Guid.NewGuid().ToString("N");

        var releasedDisplays = new List<(Main Host, PalDialogueDisplay Display, int PaletteCountAtRelease, int RestoreCountAtRelease)>();
        try
        {
            for (int cycle = 0; cycle < 3; cycle++)
            {
                var selection = GameSceneConfiguration.FromArguments(
                    "--world-manifest", fixture.ManifestUri,
                    "--dialogue-directory", dialogueDirUri,
                    "--story-language", "zh-Hans",
                    "--save-directory", saveRoot,
                    "--battle-seed", "1");

                Main mainRef;
                PalDialogueDisplay displayRef;
                using (var host = new MultiSceneWorldHostTests.WorldHost(selection))
                {
                    host.AssertHealthy();
                    await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

                    mainRef = host.Main;
                    displayRef = host.Main.Display!;
                    AssertThat(displayRef).IsNotNull();
                    AssertThat(GetEventSubscriberCount(displayRef, "ActivePaletteChanged")).IsEqual(1);
                    AssertThat(GetEventSubscriberCount(displayRef, "BackgroundRestoreRequested")).IsEqual(1);

                    // Start a real 1-line dialogue: Attach() emits ActivePaletteChanged exactly once
                    Color[] palette = host.Main.WorldCompositor!.Palette.CopyActiveColors();
                    int paletteBefore = host.Main.WorldDialoguePaletteChangedCount;
                    int restoreBefore = host.Main.WorldDialogueBackgroundRestoreCount;

                    displayRef.Start(language, font, portrait, prompts, palette, startMessageId: 1, span: 1, portraitId: 0, commandColor: 0, inheritedColor: 0);
                    AssertThat(host.Main.WorldDialoguePaletteChangedCount - paletteBefore).IsEqual(1);

                    // Advance dialogue to completion: ClearDisplay emits BackgroundRestoreRequested exactly once
                    await host.Wait(() => displayRef.Current?.Phase == Pal.Core.Dialogue.DialogueDisplayPhase.WaitingForAdvance);
                    host.Tap(Key.Enter);
                    await host.Wait(() => displayRef.Current?.Phase == Pal.Core.Dialogue.DialogueDisplayPhase.Completed);

                    AssertThat(host.Main.WorldDialogueBackgroundRestoreCount - restoreBefore).IsEqual(1);

                    // Detach display before WorldHost disposal so it stays a live object after Main._ExitTree() -> ReleaseWorld()
                    displayRef.GetParent()?.RemoveChild(displayRef);
                }

                // After ReleaseWorld(), Main must have zero subscriptions left on the released PalDialogueDisplay
                AssertThat(GetEventSubscriberCount(displayRef, "ActivePaletteChanged")).IsEqual(0);
                AssertThat(GetEventSubscriberCount(displayRef, "BackgroundRestoreRequested")).IsEqual(0);
                AssertThat(GetEventSubscriberCount(displayRef, "Failed")).IsEqual(0);
                AssertThat(GetEventSubscriberCount(displayRef, "UpdateCompleted")).IsEqual(0);

                releasedDisplays.Add((mainRef, displayRef, mainRef.WorldDialoguePaletteChangedCount, mainRef.WorldDialogueBackgroundRestoreCount));
            }

            // Triggering Start() with a Clear message (synchronously emits both ActivePaletteChanged and BackgroundRestoreRequested)
            // on every previously released PalDialogueDisplay must invoke 0 handlers on its released Main.
            Color[] testPalette = Enumerable.Range(0, 256).Select(i => new Color(i / 255f, 0.2f, 0.4f, 1f)).ToArray();
            var root = ((SceneTree)Engine.GetMainLoop()).Root;
            foreach (var (releasedMain, releasedDisplay, paletteCountAtRelease, restoreCountAtRelease) in releasedDisplays)
            {
                root.AddChild(releasedDisplay);
                try
                {
                    releasedDisplay.Start(language, font, portrait, prompts, testPalette, startMessageId: 2, span: 1, portraitId: 0, commandColor: 0, inheritedColor: 0);
                }
                finally
                {
                    root.RemoveChild(releasedDisplay);
                }
                AssertThat(releasedMain.WorldDialoguePaletteChangedCount).IsEqual(paletteCountAtRelease);
                AssertThat(releasedMain.WorldDialogueBackgroundRestoreCount).IsEqual(restoreCountAtRelease);
            }
        }
        finally
        {
            foreach (var (_, releasedDisplay, _, _) in releasedDisplays)
            {
                if (GodotObject.IsInstanceValid(releasedDisplay))
                    releasedDisplay.Free();
            }

            string saveDir = ProjectSettings.GlobalizePath(saveRoot);
            if (Directory.Exists(saveDir))
                Directory.Delete(saveDir, recursive: true);
        }
    }

    private static void VerifyRg8Image(
        Image img,
        ImageTexture texture,
        int expectedWidth,
        int expectedHeight,
        ReadOnlySpan<byte> expectedIndices,
        ReadOnlySpan<byte> expectedAlpha)
    {
        AssertThat(texture.GetWidth()).IsEqual(expectedWidth);
        AssertThat(texture.GetHeight()).IsEqual(expectedHeight);
        AssertThat(img).IsNotNull();
        AssertThat(img.GetWidth()).IsEqual(expectedWidth);
        AssertThat(img.GetHeight()).IsEqual(expectedHeight);
        AssertThat(img.GetFormat()).IsEqual(Image.Format.Rg8);

        byte[] data = img.GetData();
        int pixelCount = expectedWidth * expectedHeight;
        AssertThat(data.Length).IsEqual(pixelCount * 2);

        for (int i = 0; i < pixelCount; i++)
        {
            byte expectedG = expectedAlpha.IsEmpty ? (byte)255 : expectedAlpha[i];
            if (data[i * 2] != expectedIndices[i] || data[i * 2 + 1] != expectedG)
            {
                throw new InvalidOperationException(
                    $"RG8 mismatch at pixel {i}: expected ({expectedIndices[i]}, {expectedG}), got ({data[i * 2]}, {data[i * 2 + 1]}).");
            }
        }
    }

    private static int GetEventSubscriberCount(object target, string eventFieldName)
    {
        FieldInfo? field = target.GetType().GetField(eventFieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field?.GetValue(target) is not Delegate del)
            return 0;
        return del.GetInvocationList().Length;
    }

    private static (PalDialogueLanguage Language, PalDialogueFont Font, PalDialogueIndexedImage Portrait, PalDialogueIndexedImage[] Prompts)
        BuildSyntheticDialogueResources(string dialogueDirUri)
    {
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(dialogueDirUri));

        var font = new PalDialogueFont { SourceIdentity = "m10-b4-synthetic-font" };
        foreach (Rune rune in "HeloWrd0123456789 ".EnumerateRunes())
            font.Glyphs.Add(new PalDialogueGlyph { Codepoint = rune.Value, Width = 8, Height = 15, RowBytes = 1, Bitmap = new byte[15] });
        SaveResource(font, $"{dialogueDirUri}/Font.tres");

        var language = new PalDialogueLanguage
        {
            Language = "zh-Hans",
            SourceIdentity = "1111111111111111111111111111111111111111111111111111111111111111",
        };
        var messageRange = new PalDialogueMessageRange { StartMessageId = 1, EndMessageId = 2 };
        messageRange.Entries.Add(new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "Hello" });
        messageRange.Entries.Add(new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Clear });
        language.Messages.Add(messageRange);

        var clearOnlyRange = new PalDialogueMessageRange { StartMessageId = 2, EndMessageId = 3 };
        clearOnlyRange.Entries.Add(new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Clear });
        language.Messages.Add(clearOnlyRange);
        SaveResource(language, $"{dialogueDirUri}/Language.zh-Hans.tres");

        var prompts = new PalDialogueIndexedImage[3];
        for (int i = 0; i < 3; i++)
        {
            prompts[i] = new PalDialogueIndexedImage
            {
                Width = 8,
                Height = 8,
                PaletteIndices = new byte[64],
                Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
            };
            SaveResource(prompts[i], $"{dialogueDirUri}/Prompt-{i:D2}.tres");
        }

        var portrait = new PalDialogueIndexedImage
        {
            Width = 8,
            Height = 8,
            PaletteIndices = new byte[64],
            Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
        };
        SaveResource(portrait, $"{dialogueDirUri}/Portrait-001.tres");

        return (language, font, portrait, prompts);
    }

    private static void SaveResource(Resource resource, string uri)
    {
        Error err = ResourceSaver.Save(resource, uri);
        if (err != Error.Ok)
            throw new IOException($"Failed to save synthetic resource {uri}: {err}");
    }
}
