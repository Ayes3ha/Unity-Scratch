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
- `Brush Radius`: Radius in mask pixels.
- `Brush Spacing`: Distance between interpolated brush stamps, as a fraction of radius.
- `Brush Strength`: How strongly each stamp reveals the mask.
- `Brush Texture`: Optional readable grayscale/alpha brush texture for noisy or soft-edged strokes.
- `Complete Threshold`: Progress value that invokes `On Completed`.
- `Coverage Grid Size`: Low-resolution CPU grid used to estimate progress without GPU readback.
- `Material Template`: Optional material using `UI/ScratchCard/Cover`. If empty, the component loads the included shader and creates a runtime material.
- `Disable Interaction When Complete`: If enabled, scratching stops after `Complete Threshold` is reached. If disabled, `On Completed` still fires once, but the player can keep scratching.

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
- `Brush Radius`: 32-48
- `Brush Spacing`: 0.25-0.4
- `Coverage Grid Size`: 96-128

Avoid large values such as a 2048 mask with a 128-pixel brush on mobile. The CPU version changes pixels and uploads texture data, so cost grows with brush area and mask size.

The script avoids GPU readback. Completion progress is estimated from a low-resolution CPU grid, which is cheaper and stable on mobile.

## Upgrade Path To RenderTexture

The current display shader already expects a scratch mask:

```text
finalCoverAlpha = coverAlpha * (1 - scratchMask)
```

A later GPU backend can replace the CPU mask writer with a `RenderTexture` writer:

- Keep `ScratchCardUGUI` as input and event owner.
- Replace CPU pixel stamping with brush draws into a RenderTexture.
- Keep the same `UI/ScratchCard/Cover` shader.
- Keep CPU coverage grid for progress to avoid expensive GPU readbacks.

For broad mobile compatibility, the GPU version should prefer:

- `RenderTextureFormat.R8` when supported.
- Fallback to `RenderTextureFormat.ARGB32`.
- Basic alpha blending instead of compute shaders or GPU readback.

## Known Constraints

- The cover should use a default `RawImage.uvRect` unless the script is driving it. The component updates shader UV mapping for the current uvRect, but animated uvRect usage should be tested.
- The CPU version needs readable custom brush textures.
- The included runtime shader loading is convenient for prototypes. For production builds, assigning a material template that references the shader is still recommended.
