# Changelog

Releases use plain version numbers from 0.2.0 on; earlier entries keep their
development labels. The entries below record versions delivered to the public
source repository; older history remains in Git.

## [0.3.0] - 2026-12-13

### Added

- Try five guided examples and check each task against the simulation record.
- Build an external inspection module with the Mono8 sample in the inspection SDK.
- Move a recipe, its revisions and referenced project files in a single
  `.ovmachinepack` file. Import checks each file and opens a new editable copy.
- Reconnect a moved specimen folder and check that it matches the active cameras.
- Choose a fixed industrial specimen or shuffle samples by industry. Cameras
  inspecting the same product use the same specimen within an industry.
  Capture history records the selected sample.
- Reuse the .NET libraries for specimen loading, textured surface geometry,
  atomic file writes and recipe copies outside the WPF application.

### Changed

- Improve simulated scratch contrast on dark industrial specimens.
- The core build focuses on equipment layout, generated sequences,
  built-in image and height checks, and cycle results. Recipes retain
  settings for optional features when saved in the core. A run requiring
  unavailable equipment or processing reports the missing capability.
- The module loader checks dependencies before activation. The public
  example uses the conveyor inspection cell with ordinary camera decisions.
- Recipe exports verify current and historical inputs. Save As keeps relative
  paths and protects assets when a document was saved before cleanup failed.
- The inspection cell uses localized names for new equipment and sequence
  steps. Saved recipe names remain unchanged.

## [0.2.0] - 2026-11-29

### Changed

- First release with a plain version number. The source is the same as `v0.2.0-dev.81` below.

## `v0.2.0-dev.81` (2026-10-18)

- Introduce the six-workspace interface for equipment, process authoring,
  acquisition, simulation, experiments and result analysis.
- Add explicit single-step authoring, sequence flow views, teaching-settings
  navigation, camera preparation summaries and equipment-fault target details.
- Retain explicit Apply, Save and Run actions and replace the README with the
  current interface and supported workflows.

## `v0.2.0-dev.69` (2026-10-01)

- Preserve pause while waiting for an external inspection result and keep
  run controls responsive during result waiting.

## `v0.2.0-dev.68` (2026-10-01)

- Preserve the full acquisition image with long camera names and keep image
  settings reachable in compact layouts.

## `v0.2.0-dev.67` (2026-10-01)

- Preserve image aspect ratio, restore scene input between grid lines, and
  retain image settings when undoing a layout change.

## `v0.2.0-dev.66` (2026-10-01)

- Recover from unreadable images and cancellation at the start of repeat validation.

## `v0.2.0-dev.65` (2026-10-01)

- Expand schematic equipment profiles and correct language-initialization
  and inspection-validation build issues.

## `v0.2.0-dev.64` (2026-10-01)

- Improve run controls, material-flow status and camera settings; preserve
  manual-control ownership across pause and resume.

## `v0.2.0-dev.62` (2026-09-29)

- Add station/unit navigation, top and oblique equipment views, and a large-layout overview.

## `v0.2.0-dev.23` (2026-09-22)

- Extend external inspection-result integration.

## `v0.2.0-dev.22` (2026-09-22)

- Add external inspection results and machine-operation displays.
