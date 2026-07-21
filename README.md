# Quick Retry

A Slay the Spire 2 mod that adds a **Retry** button to the game over screen after a loss.
One click restarts a fresh run as the same character at the same Ascension, on a new random
seed. No more clicking back through the main menu and character select after every death.

## Install

The easiest way is subscribing on the Steam Workshop, Steam handles download and updates
automatically:

**[Quick Retry on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3757043295)**

Then launch the game and enable it in the Mods menu.

Manual install: grab `QuickRetry.dll` and `QuickRetry.json` from a release (or build from
source, below) and drop them into a `mods/QuickRetry/` folder next to the game executable.

## What it does

* A Retry button appears beside the Main Menu button whenever you lose a run
* One click starts a new run: same character, same Ascension level
* Fresh random seed every time, with acts rolled exactly like a normal embark

## What it doesn't touch

* No gameplay, RNG, balance, or content changes. Runs started by Retry are plain vanilla runs
* Singleplayer Standard runs only. The button stays out of daily runs and multiplayer
* Victories are untouched. Retry only shows after a defeat

## Playing modded for the first time?

Slay the Spire 2 keeps modded progress on a separate profile (base game behavior, not this
mod). If your unlocks seem missing, that's why. To bring your vanilla progress along, either
copy your profile folder from `SlayTheSpire2\steam\<your id>\profile1` into the
`modded\profile1` folder next to it while the game is closed, or use a save-sync mod such as
BetterSaves or UnifiedSavePath (both on Nexus Mods).

Works on both the live branch (v0.107.1 and later) and the beta branch (v0.109.0): the
one API the two branches disagree on is resolved at runtime. Early Access updates can
change internals; if a patch breaks the button, an update will (likely) follow.

---

## Building from source

Requires the .NET 9 SDK and a Slay the Spire 2 install (the project references `sts2.dll`,
`0Harmony.dll`, and `GodotSharp.dll` from the game's data folder).

```powershell
.\build.ps1                      # builds + installs to the game's mods folder
.\build.ps1 -NoInstall           # just stage into dist/
.\build.ps1 -GameDir "D:\..."    # non-default Steam library
```

The game only scans for mods at startup, so restart it after installing. A local
`mods/QuickRetry` folder takes priority over the Workshop copy, which is handy for testing
changes against your subscription.

## How it works

* A Harmony postfix on `NGameOverScreen._Ready` clones the vanilla "Return to Main Menu"
  button (minus its signal connections), relabels it "Retry", and lays the pair out
  symmetrically around the screen center. Only injected on a loss in a singleplayer
  standard run.
* Postfixes on `NReturnToMainMenuButton.OnEnable/OnDisable` keep the retry button's
  visibility in lockstep with the main menu button (appears after the score summary
  animation, hides behind overlays, etc.).
* On click it replicates the character select embark path: `SeedHelper.GetRandomSeed()`,
  act list from `ActModel.GetRandomList` seeded with the new seed's deterministic hash,
  fade out, `RunManager.CleanUp()`, then `NGame.StartNewSingleplayerRun(...)` with the
  dead run's character and ascension.

## Updating for game patches

Early Access updates can change method signatures. After a game update, rebuild; if the
game's `release_info.json` version changed, re-verify these touch points in `sts2.xml` /
ILSpy before shipping:

* `NGameOverScreen._Ready` fields: `_runState`, `_mainMenuButton`
* `NReturnToMainMenuButton._showPosition`, `_hsv`
* `NGame.StartNewSingleplayerRun(character, shouldSave, acts, modifiers, seed, gameMode, ascensionLevel, dailyTime)`
* `ActModel.GetRandomList(Rng, UnlockState, bool)` and the `"act_selection"` RNG stream name

`StringHelper.GetDeterministicHashCode` and the `Rng(seed, name)` constructor are called
through reflection (see `CreateActSelectionRng`), because their signatures differ between
the live branch (int hash, 32-bit seed) and the beta branch (ulong hash and seed). One DLL
serves both branches, so `min_game_version` should track the LIVE branch's version, not
the beta's. Steam's beta branch usually runs ahead of live; requiring the beta's version
locks out every live-branch subscriber (this happened with v1.2.0).

## Workshop updates

The `workshop/` folder is a [Mega Crit ModUploader](https://github.com/megacrit/sts2-mod-uploader)
workspace tied to the published item via `workshop/mod_id.txt`. To ship an update:
`build.ps1` (it refreshes `workshop/content/`), bump `changeNote` in `workshop/workshop.json`,
then run `ModUploader.exe upload -w <path to workshop/>` with Steam running.
