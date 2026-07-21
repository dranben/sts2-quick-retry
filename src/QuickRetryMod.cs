using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.addons.mega_text;
using Rng = MegaCrit.Sts2.Core.Random.Rng;

namespace QuickRetry;

[ModInitializer(nameof(Initialize))]
public static class QuickRetryMod
{
    public const string HarmonyId = "dranben.quickretry";
    public const string ButtonName = "QuickRetryButton";

    public static void Initialize()
    {
        new Harmony(HarmonyId).PatchAll(typeof(QuickRetryMod).Assembly);
        Log.Info("[QuickRetry] Loaded. Retry button will appear on the game over screen after a loss.");
    }
}

/// <summary>
/// Works around a game-side crash that makes modded startup fail (a hard access
/// violation) on a large fraction of launches.
///
/// The crash is a Godot .NET finalizer-thread race: during boot the GC's finalizer
/// thread disposes a GodotObject whose native counterpart has already been freed, and
/// godotsharp_internal_object_disposed access-violates on the stale pointer. The native
/// free that sets this up is Sentry's teardown: for any modded session the game calls
/// SentryService.Shutdown() mid-boot (from AfterGameInit), which disposes the native
/// Sentry GDExtension while the finalizer thread is still busy with boot allocations.
///
/// That mid-boot shutdown is pure redundancy. DisableSentryIfModded() has already fully
/// muted Sentry for modded sessions right after mods load: the managed SDK via the
/// _suppressAllEvents flag (first line of FilterEvent) and the native SDK via an
/// AlwaysRejectEvent sampler. So nothing is reported either way; Shutdown()'s only effect
/// is the dangerous native disposal. We skip that one specific call and leave Sentry
/// alive-but-silent, which the native side already does by design. No telemetry leaks,
/// and the real SentryService.Shutdown() at app exit (_ExitTree, after the game has
/// finished initializing) still runs untouched.
/// </summary>
[HarmonyPatch(typeof(SentryService), "Shutdown")]
internal static class SkipModdedBootSentryShutdownPatch
{
    private static readonly FieldInfo? _isGameInitializedField =
        AccessTools.Field(typeof(SentryService), "_isGameInitialized");

    // A Prefix returning false skips the original method.
    private static bool Prefix()
    {
        try
        {
            // Only the mid-boot Shutdown runs before the game is initialized; the
            // exit-time one runs after. Guard on that so we only skip the risky one.
            bool gameInitialized = (bool)(_isGameInitializedField?.GetValue(null) ?? true);
            if (!gameInitialized && ModManager.IsRunningModded())
            {
                Log.Info("[QuickRetry] Skipping Sentry's redundant mid-boot shutdown to avoid the modded-startup finalizer crash.");
                return false;
            }
        }
        catch (Exception e)
        {
            // If anything about the guard is wrong on a future game version, fall back
            // to the stock behavior rather than risk breaking shutdown.
            Log.Warn($"[QuickRetry] Sentry-shutdown guard failed, letting the original run: {e}");
        }
        return true;
    }
}

/// <summary>
/// Injects the Retry button into the game over screen after it finishes setting itself up.
/// </summary>
[HarmonyPatch(typeof(NGameOverScreen), "_Ready")]
internal static class GameOverScreenReadyPatch
{
    private static readonly FieldInfo _runStateField = AccessTools.Field(typeof(NGameOverScreen), "_runState");
    private static readonly FieldInfo _mainMenuButtonField = AccessTools.Field(typeof(NGameOverScreen), "_mainMenuButton");
    private static readonly FieldInfo _showPositionField = AccessTools.Field(typeof(NReturnToMainMenuButton), "_showPosition");
    private static readonly FieldInfo _hsvField = AccessTools.Field(typeof(NReturnToMainMenuButton), "_hsv");

    private static void Postfix(NGameOverScreen __instance)
    {
        try
        {
            Inject(__instance);
        }
        catch (Exception e)
        {
            Log.Error($"[QuickRetry] Failed to add Retry button: {e}");
        }
    }

    private static void Inject(NGameOverScreen screen)
    {
        var runState = (RunState?)_runStateField.GetValue(screen);
        if (runState == null)
        {
            return;
        }

        // Only offer Retry after a loss, in a standard singleplayer run.
        bool win = runState.CurrentRoom?.IsVictoryRoom ?? false;
        if (win || runState.GameMode != GameMode.Standard)
        {
            return;
        }
        if (RunManager.Instance.NetService.Type != NetGameType.Singleplayer)
        {
            return;
        }

        var mainMenuButton = (NReturnToMainMenuButton)_mainMenuButtonField.GetValue(screen)!;

        // Clone the main menu button so we inherit the exact art, shaders, and animations.
        // Flags: Groups | Scripts | UseInstantiation, deliberately NOT Signals, so the clone
        // doesn't also fire OnMainMenuButtonPressed.
        const int duplicateFlags = (int)(Node.DuplicateFlags.Groups | Node.DuplicateFlags.Scripts | Node.DuplicateFlags.UseInstantiation);
        var retryButton = (NReturnToMainMenuButton)mainMenuButton.Duplicate(duplicateFlags);
        retryButton.Name = QuickRetryMod.ButtonName;
        mainMenuButton.GetParent().AddChild(retryButton);

        // Center the pair on the actual screen center: convert the screen's center
        // into the buttons' parent space, then lay both buttons out from their
        // measured widths. No dependence on where the vanilla button happened to sit.
        Vector2 vanillaShowPosition = (Vector2)_showPositionField.GetValue(mainMenuButton)!;
        var buttonParent = (Control)mainMenuButton.GetParent();
        Vector2 screenCenterGlobal = screen.GlobalPosition + screen.Size * 0.5f;
        Vector2 centerInParent = buttonParent.GetGlobalTransform().AffineInverse() * screenCenterGlobal;

        const float gapBetweenButtons = 80f;
        float y = vanillaShowPosition.Y;
        Vector2 retryPosition = new Vector2(centerInParent.X - gapBetweenButtons * 0.5f - retryButton.Size.X, y);
        Vector2 mainPosition = new Vector2(centerInParent.X + gapBetweenButtons * 0.5f, y);

        _showPositionField.SetValue(mainMenuButton, mainPosition);
        mainMenuButton.Position = mainPosition;
        _showPositionField.SetValue(retryButton, retryPosition);
        retryButton.Position = retryPosition;
        retryButton.GetNode<MegaLabel>("Label").SetTextAutoSize("Retry");

        // Duplicate() shares resources, so both buttons point at the same hover
        // ShaderMaterial; give the clone its own copy (and refresh the cached field,
        // since its _Ready already grabbed the shared one).
        var image = retryButton.GetNode<TextureRect>("Image");
        var ownMaterial = (ShaderMaterial)image.Material.Duplicate();
        image.Material = ownMaterial;
        _hsvField.SetValue(retryButton, ownMaterial);

        int ascension = runState.AscensionLevel;
        ModelId characterId = LocalContext.GetMe(runState).Character.Id;
        retryButton.Connect(
            NClickableControl.SignalName.Released,
            Callable.From<NButton>(_ => RetryRunner.OnRetryPressed(screen, characterId, ascension)));

        // Stays hidden until the main menu button enables (see sync patches below).
        retryButton.Disable();
        Log.Info($"[QuickRetry] Retry button armed: {characterId.Entry}, Ascension {ascension}.");
    }
}

/// <summary>
/// The Retry button clones the main menu button's look; these two patches also make it
/// follow the main menu button's enable/disable lifecycle so it appears and hides at the
/// same moments (end of summary animation, overlays, etc.).
/// </summary>
[HarmonyPatch(typeof(NReturnToMainMenuButton), "OnEnable")]
internal static class MainMenuButtonEnablePatch
{
    private static void Postfix(NReturnToMainMenuButton __instance)
    {
        MainMenuButtonSync.Mirror(__instance, enable: true);
    }
}

[HarmonyPatch(typeof(NReturnToMainMenuButton), "OnDisable")]
internal static class MainMenuButtonDisablePatch
{
    private static void Postfix(NReturnToMainMenuButton __instance)
    {
        MainMenuButtonSync.Mirror(__instance, enable: false);
    }
}

internal static class MainMenuButtonSync
{
    public static void Mirror(NReturnToMainMenuButton source, bool enable)
    {
        // The retry button is itself an NReturnToMainMenuButton; don't recurse.
        if (source.Name == QuickRetryMod.ButtonName)
        {
            return;
        }
        var retryButton = source.GetParent()?.GetNodeOrNull<NReturnToMainMenuButton>(QuickRetryMod.ButtonName);
        if (retryButton == null || retryButton.IsEnabled == enable)
        {
            return;
        }
        if (enable)
        {
            retryButton.Enable();
        }
        else
        {
            retryButton.Disable();
        }
    }
}

internal static class RetryRunner
{
    private static bool _retrying;

    public static void OnRetryPressed(NGameOverScreen screen, ModelId characterId, int ascension)
    {
        if (_retrying)
        {
            return;
        }
        _retrying = true;
        try
        {
            TaskHelper.RunSafely(RetryAsync(characterId, ascension));
        }
        catch (Exception e)
        {
            // A MissingMethodException here means this game version changed a signature
            // RetryAsync binds to; surface it instead of leaving a silently dead button.
            _retrying = false;
            Log.Error($"[QuickRetry] Retry could not start, likely a game version incompatibility: {e}");
        }
    }

    private static async Task RetryAsync(ModelId characterId, int ascension)
    {
        try
        {
            CharacterModel? character = ModelDb.AllCharacters.FirstOrDefault(c => c.Id == characterId);
            if (character == null)
            {
                Log.Error($"[QuickRetry] Could not resolve character {characterId.Entry}; aborting retry.");
                return;
            }

            // Same recipe as the character select screen's embark path: fresh seed,
            // act list derived deterministically from that seed.
            string seed = SeedHelper.GetRandomSeed();
            Rng actRng = CreateActSelectionRng(seed);
            List<ActModel> acts = ActModel.GetRandomList(actRng, SaveManager.Instance.GenerateUnlockStateFromProgress(), false).ToList();

            Log.Info($"[QuickRetry] Retrying as {character.Id.Entry} at Ascension {ascension} with new seed {seed}.");

            await NGame.Instance.Transition.FadeOut(0.8f, character.CharacterSelectTransitionPath);

            // RunManager refuses to start a new run while the old state exists; this is the
            // same cleanup ReturnToMainMenu performs after a run ends.
            RunManager.Instance.CleanUp();

            await NGame.Instance.StartNewSingleplayerRun(
                character,
                shouldSave: true,
                acts,
                Array.Empty<ModifierModel>(),
                seed,
                GameMode.Standard,
                ascension);
        }
        catch (Exception e)
        {
            Log.Error($"[QuickRetry] Retry failed: {e}");
            await NGame.Instance.ReturnToMainMenuWithInternalError(e);
        }
        finally
        {
            _retrying = false;
        }
    }

    /// <summary>
    /// Builds the act-selection Rng the same way the game's embark path does, resolving
    /// the seed hash and Rng constructor by reflection. The live and beta branches
    /// disagree on these signatures (live v0.107.1: int hash cast to a uint seed;
    /// beta v0.109.0: ulong hash into a ulong seed), and a direct call compiled against
    /// either one throws MissingMethodException on the other at JIT time.
    /// </summary>
    private static Rng CreateActSelectionRng(string seed)
    {
        MethodInfo? hashMethod = AccessTools.Method(typeof(StringHelper), "GetDeterministicHashCode", new[] { typeof(string) });
        if (hashMethod == null)
        {
            throw new MissingMethodException("StringHelper.GetDeterministicHashCode(string) not found.");
        }
        object hash = hashMethod.Invoke(null, new object[] { seed })!;

        ConstructorInfo? ctor = typeof(Rng).GetConstructors()
            .FirstOrDefault(c =>
            {
                ParameterInfo[] p = c.GetParameters();
                return p.Length == 2 && p[0].ParameterType.IsPrimitive && p[1].ParameterType == typeof(string);
            });
        if (ctor == null)
        {
            throw new MissingMethodException("Rng(seed, name) constructor not found.");
        }

        // Reduce the hash to raw bits, then fit them to the constructor's seed type
        // unchecked, reproducing each branch's own cast exactly.
        ulong bits = hash switch
        {
            int i => unchecked((uint)i),
            uint u => u,
            long l => unchecked((ulong)l),
            ulong ul => ul,
            _ => Convert.ToUInt64(hash),
        };
        Type seedType = ctor.GetParameters()[0].ParameterType;
        object seedArg =
            seedType == typeof(ulong) ? bits :
            seedType == typeof(uint) ? unchecked((uint)bits) :
            seedType == typeof(long) ? unchecked((long)bits) :
            seedType == typeof(int) ? unchecked((int)bits) :
            Convert.ChangeType(bits, seedType);
        return (Rng)ctor.Invoke(new[] { seedArg, "act_selection" });
    }
}
