# Qualification

| Case | Configuration | State |
| --- | --- | --- |
| Development host | Windows Home 26H2 build 26300.9974 x64, local C: NTFS | Passed locked build and native launch on this machine |
| First deployment | Same edition/build x64, fresh offline machine without shared Windows App SDK or .NET, writable NTFS | Not run |
| Lightweight deployment | Shared .NET 10 and Windows App Runtime 2.7.2, root launcher with Data/Application | Headless launcher, settings migration and update rollback passed. Native shared-runtime launch and clean-machine setup await owner verification. |
| Move/update | Closed portable store moved on local NTFS, exact store identity and preferences retained, v1 catalogue protected and migrated | Passed isolated tests. Separate clean-machine update remains not run |
| Native interactions | Native folder selection, keyboard row menu, Save as, cancellation, retained session and disabled commands | Passed on development desktop. Narrator, contrast themes and display scaling remain not run |
| Selected-save panel | Frozen two-slot PC example on the same development desktop | Passed independent total playtime checks for each row. Checking balance, two character labels and relationship display matched the supplied in-game screens. Empty row cleared the panel. |
| Selected navigation item | Saves and Settings in expanded and compact modes | Pixel checks passed in light and dark themes. The selected fill extends through the area of the former accent line. |
| PC occupied manual-slot replacement | Recalibration from manual 03 into manual 01 in an isolated LarpCity provider | Passed on-disk readback and independent data/header comparisons, original file preservation, cancellation, changes during review and interrupted-operation reconciliation. The owner will check the native UI and in-game load/save/reload. |
| Empty and repeated PC replacement | Ordinary disposable profiles outside the former test-folder scope, manual 02 and 15, and empty Autosave | Passed complete container creation, empty-state protection, repeated generations, same-profile donor input, target-change rejection and reconciliation after restart. Discovery selects the highest complete generation and retains incomplete newer generations. |
| Faults | Malformed data, locks, interrupted publication/recovery and independent writers on disposable copies | Passed exercised cases, including child-process termination between component changes. Power interruption and removable media remain not run |
| Game compatibility | Installed LarpCity v1.3.1 with game package 1.0.2.1, known progress, load/save/reload | User's game menus confirm both example listings at 17%. Edited-save load/save/reload outcomes remain untested. |

Removable media, remote shares, other Windows builds and other architectures have no support claim.

## Native user review

Launch the executable linked from STATUS.md with its complete folder. The page heading should read “Saves”, with a floppy-disk icon for the sidebar item and “Source: No source selected” below the heading. Hover over and click the three-line button to close and reopen the sidebar. Its lines should stay still. Backups should be disabled beside Change source.

The title bar and taskbar should both display the project icon. Switch between Saves at the top and Settings at the bottom in expanded and compact navigation. The purple or lavender fill and the larger stationary accent should identify the selected item in each view.

Choose Change source, PC Recomp and the supplied example saves folder. Expect Autosave and 01 occupied, each with its stored title, 17% completion and local save date, and 14 blank rows. Unknown details should read “Not available”. Use Shift+F10 on 01 and Export to a new .dat outside the source and project. The result should describe original story data only. Import, Replace, Edit, Delete and Stats should be unavailable. Choose Settings, change Appearance, close and relaunch. The theme should persist and the source should be unset.

For remaining accessibility checks, repeat under Narrator, a Windows contrast theme and 150%/200% scaling. Record the candidate ID, configuration, exact control or spoken text, visible keyboard focus, picker cancellation and any clipping after narrowing the window. The details should stack beneath the list at narrow widths.

## Game qualification evidence still needed

The installed runtime and game identifiers and the observed Save and Load menu entries are in TEST_EVIDENCE.md. Use a separate disposable game data root, with its complete companion/shared storage, to establish which revision is current and whether each operation preserves unrelated progress. Record baseline load, affected operation, resulting load, in-game save and reload. The supplied example authorises read-only observation.
