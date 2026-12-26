# BB-D25 part 1: saved match reconstruction

This is a pure .NET single-player save/restore service, not the menu or a live Godot integration. The menu work follows separate review. A new match does not touch the saved slot; only an explicit `Save(path)` replaces it. Part 2 will ask for replacement confirmation before calling that API.

## Contract

- `MatchSaveSession.Create(dataDirectory, mapId, difficulty, seed, missionId)` creates the actual validated map, mission (if any), world, match statistics and opponent using the same seed/difficulty convention as the existing match driver. Use actual resolved map and difficulty for missions.
- `Submit` accepts player 1 input. `Step` warms the actual opponent, records the canonical command stream, advances a complete tick and records statistics. The exposed world is for snapshots/presentation; do not step it or directly change game state outside the session.
- A save contains a versioned/checksummed envelope, map, difficulty, optional mission, a content fingerprint, and the existing replay JSON (seed, rules hash, ordered commands and periodic/final checkpoints). A frame at the saved tick holds unexecuted pending commands, including script-generated mission orders. No old replay/wire schema changed. Fingerprint includes the Core assembly informational version (the SDK includes the Git source revision in normal repository builds), rules hash, opponent config, selected map and mission, with line endings normalized. Bump the save compatibility version when the gameplay/AI contract changes, including non-repository builds. No force-load of other versions.
- Save writes a uniquely named temporary sibling, flushes file contents to disk, closes it, and uses same-directory replacement. Failed validation does not touch a prior save. This is not a backup or a guarantee against power loss on every filesystem. The envelope checksum detects corruption, not malicious forgery.
- `Restore` reads and fully validates in isolation, reconstructing from tick 0 without rendering. Every recorded checkpoint (including start/end) and the opponent's generated command content must agree. Script-generated orders already waiting at each boundary are kept as a prefix for their player, and only the remaining local input is supplied before the opponent thinks. The exact recorded commands execute once. Match statistics and the original recording history carry forward; pending local and regenerated script commands are restored without executing an extra tick. A fresh opponent with the same seed is not equivalent. A restored session can be saved again.
- The new save reader requires the canonical replay JSON emitted by its own writer, not a permissively parsed legacy replay. It rejects missing tile coordinates, padded seeds, commands and checkpoints after the declared saved tick, missing checkpoints, other player IDs, wrong map/rules/seed (including the seed-dependent initial hash), excessive durations, unknown definition IDs and coordinates too large for integer simulation positions. Ordinary off-map ground clicks are intentional input attempts (the ray can hit outside the map); preserve their existing simulation semantics. A command at the saved tick is pending, not a command executed past the boundary. The general replay reader is unchanged; Antigravity owns its separate hardening.
- Restoration doesn't delete, overwrite, or silently migrate a file. Incompatible, damaged, ended or invalid saves are refused; file-access errors also propagate to the caller. Bounded input: 64 MiB file / 2 million ticks (about 27.8 hours at 20 Hz); cancellation checked before replay and every 256 ticks. Part 2 can retain the successfully validated reconstructed session for Continue rather than replay twice. No guarantee that arbitrary long or slower-machine loads finish within 15 seconds.

## Verification and future integration

The independent live-control tests compare complete tick hashes and viewer statistics on real Easy, Normal and Brutal matches, at a non-checkpoint save and after a continued second save. Tests also cover pending input, mission triggers (including saving exactly where the trigger generates an enemy order), incompatible version/data fingerprints, damaged JSON/checksum, divergent commands/checkpoints, cancellation and replacement/preservation. Restore elapsed time is emitted for the Windows/Linux CI TRX logs. The earlier 24,000-tick measurement and its raw evidence are retained internally; short regression timings are not a worst-case 20-minute benchmark.

No manual test cases need updating for part 1: it has no player-facing entry point. Part 2 must refuse incompatible older saves without a bypass, using the approved G45 wording: “This saved match was made in an older version of Brownout Brigade (v[X.Y]). Loading it may not work properly.” Show the version only if known, and offer Start new match or Back to menu, not Try loading anyway. The current compatibility fingerprint is opaque; an exact old product version is not recoverable from it.

Part 2 must wire the live driver's submissions/tick loop to the session, maintain actual launch/snapshot/mission presentation, avoid reading or writing the slot on Start New, and provide the approved menu and error paths. No menu, source simulation rules, AI decisions, packet format, or project configuration are changed in this part. The existing generic replay player is not changed: its use for campaign viewing must separately account for mission-script commands already queued at a simulation boundary.

### Measured implementation evidence (local Linux)

Same synthetic defensive-player input and shipped Iron Beltway seed 501 as initial measurement; all three actual opponents were still active at tick 24,000 (20 minutes at 20 Hz). Timed `Restore` includes the file read, checksum, content validation, world recreation, actual AI reconstruction, every checkpoint and statistics. No parallel tests ran during this measurement.

| Difficulty | Save file | Restore | Final hash |
| --- | ---: | ---: | --- |
| Easy | 166,772 B | 10.908 s | `24C5675A267142E7` |
| Normal | 121,023 B | 11.873 s | `2046C2CD84B4F244` |
| Brutal | 317,169 B | 12.969 s | `0DB55839C4D7DC77` |

All three matched prior measurement hashes, viewer statistics at save, and the uninterrupted match over the next 200 ticks (including statistics). These are one Linux machine's measurements, not a Windows or worst-case latency guarantee. The shorter independent live-control CI tests log the actual time on each runner, and explicitly demonstrate that a fresh same-seed AI diverges on the first step following the 907-tick save on all three difficulties.

Mission boundary regression: initial save rejected the real scripted pending enemy AttackMove order at Blackout Watch tick 600. The final implementation validates regenerated pending order(s) and preserves local pending commands without stepping or duplicates. Separately, the existing generic ReplayPlayer (unchanged, not used for warm restore) replayed the 1301-tick Blackout Watch stream with a duplicate internal order and mismatched at checkpoint 660: live and warm restore both `E978EB54B18BD002`; generic player at mismatch `A3D05980D4414D52`. BB-D26 must not assume generic replay alone handles campaign queues.

ROAD-121/122: the 12 recalc-checksum mutations cover the six AG06 replay findings in the save boundary; on the previously verified save code, missing tile coordinates, padded seed, unknown definition and overflowing coordinates were silently accepted (4 failed, 17 passed). All 12 now refuse without changing the file, and the successful ordinary off-map click control plus eight original cases give 21/21 targeted tests. This is not cryptographic authenticity: a deliberately rewritten valid match with consistently recomputed checksums/hashes is not distinguishable from the original.

## Part 2: live game and menus

A new match uses the same recording session as part 1. Save and quit works at a
paused tick boundary, including queued local orders, and returns to the start
screen. Starting or restarting a different match leaves the saved slot alone.
An existing slot is replaced only after explicit confirmation. The saved match
is local to the Godot user folder (`match.save`); it is not a cloud save.

The start screen inspects the envelope/catalog without replaying simulation, then
Continue reconstructs the actual session on a managed background worker. Progress
represents completed replay ticks, not a time estimate. Cancel prevents handoff
even if the worker has just finished. Only the main thread installs the single
validated session; the original world, AI, statistics and pending commands move
together into the new scene. Selection, camera, visual effects and open menus are
fresh presentation state, not saved simulation state.

The part 1 fingerprint includes the .NET informational version (the source
revision in ordinary repository builds), rules, AI, map, mission and save
version. Any change of source revision in those builds refuses an older save.
The opaque fingerprint cannot give an old player's exact version; the refusal
does not claim one, does not offer Try anyway, and never deletes an incompatible
or unreadable file. A continued match's actual victory or defeat retires only the
file whose SHA-256 matched the validated restore; an unrelated new match or
different replacement file survives. This is a single-instance local slot, not
an inter-process synchronization mechanism. If filesystem permissions prevent
deletion at completion, the error is logged and the file is retained.

The slot is not changed by replay inspection, cancellation or a failed write.
Core's managed session is unchanged at cancellation; no partial world enters the
live game. This does not cover arbitrary operating-system crashes or disk
hardware failures, and the previous benchmark was not a worst-case Windows load.
