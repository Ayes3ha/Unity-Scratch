# UGUI Scratch Card

## Goal

This implementation starts with a mobile-friendly prototype path:

1. Use UGUI for layout and input.
2. Use a CPU-written mask texture to reveal the cover.
3. Display the cover through a UI shader that samples the mask.
4. Keep the painter boundary simple so the mask-writing backend can later move to RenderTexture.

The first version is intentionally the "A+" route: it is still CPU-driven, but it already uses the same mask concept that a later GPU implementation would use.

## Recommended Prefab

```text
ScratchCardRoot
  RewardImage        // Image or RawImage showing the reward/content underneath.
  CoverRawImage      // RawImage above RewardImage. Add ScratchCardUGUI here.
```

`CoverRawImage` should cover the same rect as the reward content. Assign the cover texture to the RawImage as usual. The script will create a material instance at runtime and bind its generated scratch mask.

## Component

Add `ScratchCardUGUI` to the top `RawImage`.

Important fields:

- `Mask Texture Size`: Resolution of the generated scratch mask. Start with 512 on mobile.
- `Mask Filter Mode`: Use `Point` for crisp pixel grains, `Bilinear` for smoother edges.
- `Brush Radius`: Radius in mask pixels.
- `Brush Spacing`: Distance between interpolated brush stamps, as a fraction of radius.
- `Brush Strength`: How strongly each stamp reveals the mask.
- `Smooth Brush Falloff`: Enables the built-in soft circular edge. Disable it for a harder brush silhouette.
- `Smooth Brush Texture Sampling`: Uses bilinear sampling for custom brush textures. Disable it for crisp brush pixels.
- `Brush Texture`: Optional readable grayscale/alpha brush texture for noisy or soft-edged strokes.
- `Complete Threshold`: Progress value that invokes `On Completed`.
- `Material Template`: Optional material using `UI/ScratchCard/Cover`. If empty, the component loads the included shader and creates a runtime material.
- `Disable Interaction When Complete`: If enabled, scratching stops after `Complete Threshold` is reached. If disabled, `On Completed` still fires once, but the player can keep scratching.

Grain brush fields:

- `Use Random Grain`: Enables blocky random grain inside each brush stamp.
- `Grain Block Size`: Minimum grain unit in mask pixels. Use `2` for visible 2x2 pixel grains on a 512 mask.
- `Align Grain To Mask Grid`: Keeps grain blocks aligned to the full mask texture for a cleaner pixel-art look.
- `Quantize Brush To Grain Grid`: Samples the brush shape once per grain block so the silhouette itself becomes clean pixel steps.
- `Grain Density`: Chance for each grain block to reveal. Lower values create more broken scratches.
- `Grain Strength Jitter`: Random reveal strength variation for kept grain blocks.
- `Clean Center Radius`: Inner normalized radius that stays mostly solid, with little to no grain.
- `Grain Edge Blend`: How early the brush transitions from clean center to grainy edge.
- `Edge Density Multiplier`: Extra density drop toward the edge. Lower values make the outer ring more broken.
- `Edge Jitter Multiplier`: Extra reveal-strength variation toward the edge.
- `Edge Chip Chance`: Adds a few tidy missing chips near the outer ring for a playful pixel-art edge.
- `Edge Step Jitter`: Slightly varies where the outer chipped ring appears so it does not look too uniform.
- `Randomize Grain Every Stamp`: Changes the grain pattern per brush stamp.
- `Grain Seed`: Stable seed for the random hash.

## Brush Textures

For the CPU version, custom brush textures must have `Read/Write` enabled in Texture Import Settings, because the script samples brush pixels on the CPU.

Brush interpretation:

- RGB brightness controls reveal amount.
- Alpha also multiplies reveal amount.
- White opaque pixels reveal most strongly.
- Black or transparent pixels do not reveal.

If no brush texture is assigned, the component uses a built-in soft circular brush.

## Mobile Notes

The CPU prototype is meant for validation, not necessarily the final high-end version.

Recommended starting values:

- `Mask Texture Size`: 512
- `Mask Filter Mode`: Point
- `Brush Radius`: 32-48
- `Brush Spacing`: 0.25-0.4
- `Smooth Brush Falloff`: false
- `Smooth Brush Texture Sampling`: false
- `Use Random Grain`: true
- `Grain Block Size`: 2
- `Align Grain To Mask Grid`: true
- `Quantize Brush To Grain Grid`: true
- `Grain Density`: 0.55-0.75
- `Grain Strength Jitter`: 0.25-0.45
- `Clean Center Radius`: 0.35-0.55
- `Grain Edge Blend`: 0.25-0.45
- `Edge Density Multiplier`: 0.2-0.5
- `Edge Jitter Multiplier`: 0.8-1.0
- `Edge Chip Chance`: 0.12-0.22
- `Edge Step Jitter`: 0.1-0.25

Avoid large values such as a 2048 mask with a 128-pixel brush on mobile. The CPU version changes pixels and uploads texture data, so cost grows with brush area and mask size.

The script avoids GPU readback. Completion progress is accumulated while writing the CPU mask pixels, so grainy brushes do not need a full texture scan.

## Upgrade Path To RenderTexture

The current display shader already expects a scratch mask:

```text
finalCoverAlpha = coverAlpha * (1 - scratchMask)
```

A later GPU backend can replace the CPU mask writer with a `RenderTexture` writer:

- Keep `ScratchCardUGUI` as input and event owner.
- Replace CPU pixel stamping with brush draws into a RenderTexture.
- Keep the same `UI/ScratchCard/Cover` shader.
- Keep a CPU-side approximate progress tracker to avoid expensive GPU readbacks.

For broad mobile compatibility, the GPU version should prefer:

- `RenderTextureFormat.R8` when supported.
- Fallback to `RenderTextureFormat.ARGB32`.
- Basic alpha blending instead of compute shaders or GPU readback.

## Known Constraints

- The cover should use a default `RawImage.uvRect` unless the script is driving it. The component updates shader UV mapping for the current uvRect, but animated uvRect usage should be tested.
- The CPU version needs readable custom brush textures.
- The included runtime shader loading is convenient for prototypes. For production builds, assigning a material template that references the shader is still recommended.
