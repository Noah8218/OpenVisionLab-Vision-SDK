# Changelog

Notable changes to OpenVisionLab Vision SDK. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). Entries up to
3.3.0-rc.5 were moved from the SDK reference without changing their text.

## [Unreleased]

## [3.4.4] - 2026-12-11

### Changed

- The PhotoEdges example measures the gap between two USB connectors on a Raspberry Pi photo. Both READMEs show the measured gap and the result when the lower edge is masked.

## [3.4.3] - 2026-12-11

### Changed

- Refine the English and Korean README descriptions of the inspection photos, C# examples and measurement results.

## [3.4.2] - 2026-12-11

### Added

- Add runnable C# examples for Canny edges, line fitting, edge-based template matching and blob filtering on PCB photos.

### Changed

- Lead the English and Korean READMEs with inspection GIFs and photo results, and link each example to its calling code and SDK implementation.

## [3.4.1] - 2026-12-04

### Changed

- Update the English and Korean READMEs with package build instructions and images from the slot measurement example, including the missing-wall result.

## [3.4.0] - 2026-12-04

### Added

- Measure planar coordinates from taught correspondences, choose a supported caliper edge pair, and configure corner count, response and spacing per ROI.
- Add 2D measurements and evidence for affine and annular sampling, contours, object layout, periodic texture, local appearance, and edge-based matching support.
- Add 3D height-map line profiles, step height and bead profiles, full-XYZ geometry, mesh deviation regions, depth consistency, pose comparison and measurement-study calculations.
- Demonstrate fixtured slot width, corner detection, planar calibration, named pin layouts and surface appearance with reproducible inputs.

### Fixed

- Report failed caliper fit limits and matching score units precisely, including refusals near the threshold.
- Preserve safe cancellation of native edge refinement and reject padded crossed-gage identities.
- Verify relocated offline kits from caller-selected paths and isolate offline restore from SDK-installed workload packs.

### Changed

- Use a reproducible synthetic image in the 2D documentation examples.

## [3.3.0] - 2026-11-29

### Changed

- First release with a plain version number. The source is the same as `3.3.0-rc.5`. NuGet.org packages are published separately; the latest published package remains `3.3.0-rc.2`.

## [3.3.0-rc.5] - 2026-11-29

- Add `WarpageInspectionOptions.PeakToValleyTrimFraction` (default 0, valid range [0, 0.5)). Above 0, peak-to-valley excludes `floor(fraction × valid samples)` sorted plane-fit residuals from each end and also reports `PeakToValleyUntrimmed` and `PeakToValleyTrimFraction`; the plane fit, RMS and min/max residual metrics still use every valid sample.
- Add `SurfacePoseRefinementOptions.MaximumTrimmedRmse` with `SurfacePoseRefinementResult.MaximumTrimmedRmse` and `MeetsTrimmedRmseLimit`. The limit requires trimming and null leaves quality unclassified. It is diagnostic evidence for the Host: pose selection, support and execution success are unchanged, and the residual check alone does not establish pose accuracy.
- Add opt-in `RotatedCaliperTool.UseDiagnosticOverlays` (station status and fitted line/circle in input pixels) and the `Caliper.SamplingFitMilliseconds` metric without changing sampling, fitting or acceptance.
- Recheck the Matching and EdgeBased pose grid at run time and accept angle/scale bounds given in reverse order when filtering candidates.
- Extend the FirstInspection Host sample with output verification bundles, similarity calibration and frame replay, and add a WPF frame replay sample.

## [3.3.0-rc.4] - 2026-11-28

- Report the `SiftTool` match angle from the projected template top edge with the `MatchingTool` and `EdgeBasedTemplateMatchingTool` convention: 0 for an unrotated match, counter-clockwise positive. An unrotated match now reports 0° instead of 90°, and a rotation θ reports θ instead of 90° − θ; center and bounding box are unchanged.

## [3.3.0-rc.3] - 2026-11-16

- Validate active Matching grids and cap model generation while preserving configured angle bounds and worker ownership.
- Bound frame Host cancellation callbacks, expire missing acquisitions and correlate terminal faults, rejections and cancellation.
- Add opt-in Caliper quality metrics and exact-artifact/offline package consumers without changing existing public signatures or geometry success.

## [3.3.0-rc.2] - 2026-11-16

- Drain started Matching workers before releasing shared input/template data, keep Edge results on the current frame, and fit thickness reference planes from raw heights.
- Add line/circle pixel calipers with immutable evidence and separate geometry/quality outcomes, plus a device-free frame Host with bounded ownership and safe recovery.
- Extend cancellation, snapshot, package-only/offline and native-runtime checks while retaining existing public contracts and the earlier 3D compensation and physical-edge tools.

## [3.3.0-rc.1] - 2026-11-02

- Add nine-point background compensation with a separate output map and explicit reference-grid constraints.
- Add signed physical-edge gap/flush results from caller-selected edge coordinates and paired scanlines.
- Add cooperative cancellation overloads and checks in the affected 3D fitting, grid, thickness, flatness, volume, cross-section, warpage and raw-height-deviation paths while retaining existing entry points.
- Preserve declared units, input ownership and normal numerical result contracts. Synthetic numerical checks do not establish sensor accuracy or a maximum cancellation latency.

## [3.2.0-rc.5] - 2026-10-12

- Preserve original package-rejection messages in CI checks without depending on PowerShell error display formatting.

## [3.2.0-rc.4] - 2026-10-12

- Add QR text reading with immutable reading results and examples for configuration, restoration and inspection.
- Add optional 3D median/local-median CUDA execution and serialized Compute session reuse with CPU recovery.
- Preserve color Canny gradients and improve input, catalog and Windows x64 package-consumer guidance.

## [3.1.0] - 2026-10-04

- Add optional CUDA scoring for edge-based template matching, tiled large-image processing and automatic CPU fallback.
- Reduce gradient and transfer temporary memory, reuse GPU workspace within each search and release it on completion, cancellation or failure.
- Improve 2D subpixel/model-artifact workflows and 3D surface matching, datum fitting and numerical validation.

## [3.0.0] - 2026-08-05

- Introduce the `OpenVisionLab.*` package, DLL and namespace names, with a migration contract for `Lib.* 2.9.1` consumers.
