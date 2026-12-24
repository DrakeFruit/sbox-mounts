# BONELAB mount plan (Unity mounting tools)

Status: **M0–M5 done** (2026-12-22), runtime shader recompile prototype (2026-12-23) -
props, materials, sounds, avatars, static maps for all 29 levels, Unity Terrain, and
client-local holowall shader recompilation; polish ongoing (terrain grass/details/trees,
`simpleskybox`/`skygradient`, other custom shaders, non-PCM audio). Target project: this
repo's `Unity/` mount project.
Reference game install: `/home/davidg/.local/share/Steam/steamapps/common/BONELAB`
(Steam app `1592190`). All facts below were verified against that install; BONELAB
is installed and up to date (Revision build `2021.3.16f1`, Nov 2026 files).

## 1. Goal

Add `Unity.Bonelab.Mount` (`ident: bonelab`, title "BONELAB") so s&box can mount a
stock BONELAB install and expose its props/spawnables, avatars, sounds and (later)
levels as s&box resources, using the existing Unity mount framework in `Unity/Code/Base`.

Non-goals for v1: BONELAB gameplay scripts (Marrow entities, guns, vehicles, NPC AI),
campaign logic, mod.io pallets / `Mods/` / MelonLoader mods, VR-specific behaviour.
The mount reads only the stock Steam install.

## 2. What BONELAB actually ships (verified)

- **Engine**: Unity **2021.3.16f1**, IL2CPP (`GameAssembly.dll`), serialized file
  format **22**, `enable_type_tree = true` in every bundle sampled
  (`12gcartridge`, `air_conditioner`, `fast` avatar, `BONELAB_monoscripts`,
  a mesh bundle, `01descent`).
- **Data folder**: `BONELAB_Steam_Windows64_Data`.
  Loose player data is tiny: `globalgamemanagers`, `resources.assets`,
  `sharedassets0.assets`, `level0`, `Resources/`. Everything else is Addressables.
- **Addressables root**: `BONELAB_Steam_Windows64_Data/StreamingAssets/aa/StandaloneWindows64`
  - **8,329 `.bundle` files, ~11 GB**, in **84 group folders**.
  - Bundles are `UnityFS` v8, `flags = 0x243` (LZ4HC blocks, block-info at front
    padded to 16 bytes) — all supported by `Formats/AssetBundle.cs`.
  - Root files: `BONELAB_monoscripts.bundle`, `BONELAB_unitybuiltinshaders.bundle`,
    `catalog_BONELAB.json` (14 MB, 16,645 internal ids), `catalog_SLZ.Marrow.json`,
    plus `aa/catalog_MarrowGame.json` and `aa/settings.json`.
- **Content groups** (bundle counts):
  - `bonelabcontent_spawnables_assets_spawnable` 756 (~748 MB) + `_previewmesh` 757
  - `bonelabcore_spawnables_assets_spawnable` 62 (~67 MB) + `_previewmesh` 62
  - `bonelabcontent_avatars_assets_avatar` 19 (~236 MB) + `_previewmesh` 11;
    `bonelabcore_avatars_assets_avatar` 2
  - `bonelabcontent_monodiscs_assets_audioclip` 114 (~266 MB) + `_monodisc` 114
  - `bonelabcontent_levels_scenes_level` 29 (~1.8 GB);
    `bonelabcore_levels_scenes_level` 5;
    `bonelabcontent_levels_scenes_persistentscenes` 66 scenarios;
    `bonelabcontent_levels_scenes_chunkscenes` 131 scenarios (one subfolder per level)
  - `deduped_assets_*`: texture2d 2,204 (4.2 GB), material 1,057, shader 138 (412 MB),
    audioclip 1,150, gameobject 724, mesh 127, object 77 (124 MB), animationclip 92,
    cubemap 40, animatorcontroller 6, etc.
  - `backlot_*`: small SDK/test content.
- **Levels are split**: every map is a base scene bundle (`.../scenes_level/<level>.bundle`),
  plus per-chunk `..._persistentscenes/<level>/*.bundle` and additive
  `..._chunkscenes/<level>/*.bundle` (e.g. `01descent` has 13 persistent + 13 chunk scenes).
  Streaming/unload is driven by Marrow scripts at runtime; there is no single level file.
- **Materials**: URP build (no built-in Standard shader). Sampled material properties are
  URP-Lit shaped: `_BaseMap`, `_BaseColor`, `_BumpMap`, `_MetallicGlossMap`, `_EmissionMap`,
  `_Metallic`, `_Smoothness`, `_Surface`, `_WorkflowMode`. 138 custom shader bundles exist
  (`lit`, `litmas*`, `litdecalsplatter`, `litsubsurfaceparallax`, `parallax*`,
  `holographic*`, `luxurp*`, `slz*`, particles, skyboxes, post-processing).
- **Audio**: clips are FSB5 single-sample banks; sampled SFX are **PCM16 (mode 2)** —
  the existing `AudioData` PCM path should work (verify offsets for 2021.3).
- **Scripts**: MonoBehaviours reference `BONELAB_monoscripts.bundle`; type trees are present,
  so field names/layout are readable even though the game is IL2CPP.
- **Install pollution**: the local install has MelonLoader, `Mods/`, `UserData/`,
  `UserLibs/` — the mount must ignore all of it.

## 3. Fit with the existing Unity mount framework

Works as-is:
- UnityFS v7/v8 LZ4 bundles, format 22 serialized files (`AssetBundle`, `SerializedFile`).
- Type trees (`Layout.ReadTree`) for mesh/renderer/collider/rigidbody fields.
- Script name lookup via MonoScript references (include `BONELAB_monoscripts.bundle`).
- `StandardMaterial.Create` already reads URP-Lit slots (`_BaseMap`, `_BaseColor`,
  `_BumpMap`, `_MetallicGlossMap`, `_EmissionMap`, `_Surface`/`_SURFACE_TYPE_TRANSPARENT`).
- `ModelSource`/`ModelLoader`/`CharacterBuilder` prefab + rig discovery.
- `AudioData`/`SoundLoader` for PCM16 FSB5 clips.

Needs work (base or mount-level):
1. **Bundle count scale**: `UnityData.AddBundle` keeps one open `FileStream` per bundle in
   `streams` forever and calls `packed.Add`. 8,329 open fds blows the default 1024 limit,
   and they are all opened up front. Needs lazy stream opening / LRU + duplicate-safe map
   (see §4).
2. **Indexing cost**: `ResourceIndex.Discover` scans every serialized file of every bundle
   (objects + prefab scene graphs) on cold run. With 8k bundles this needs caching keyed on
   game build hash (`m_BuildResultHash` from `catalog_BONELAB.json` / managers GUID) and
   an allowlist/scope so we don't index the whole 11 GB on every mount.
3. **Maps**: `ResourceIndex` only finds maps from `BuildSettings` + loose `levelN` files, and
   `MapLoader` takes a single `SerializedFile`. BONELAB maps are scene files inside bundles
   split across 3 bundle groups. Needs a scene hook in `ResourceIndex` and a multi-scene
   map builder (or statically merged scenes).
4. **Game-specific hooks** (mount-level, same shape as `Rust/Mount.cs` and
   `LittleKitty/Mount.cs`): `IsPassable` layers/surfaces, `IsHidden`, `SurfaceName`,
   `CreateMaterial` shader routing, `MapTitle`, player-start detection, optional
   `GenerateRagdolls` for avatars.
5. **Shader coverage**: add `BonelabMaterial` for the handful of custom shaders that
   account for most materials; everything else falls back to `StandardMaterial`.

## 4. Proposed structure

```
Unity/Code/Games/Bonelab/
  Mount.cs              GameMount subclass + game hooks
  BonelabContent.cs     bundle scoping, catalog/title metadata, level grouping
  BonelabMaterial.cs    CreateMaterial shader routing (mirrors LittleKittyMaterial)
Unity/Assets/shaders/bonelab/   only if a custom .shader is needed
```

Base edits (small, justified):
- `Unity/Code/Base/Formats/UnityData.cs`
  - store bundle locations lazily; open/close streams on demand (or keep a small LRU),
    and make `packed.Add` collision-tolerant (or verify CAB names are unique across the set).
  - keep `AddBundle` returning serialized entry names as today so `ResourceIndex` is unchanged.
- `Unity/Code/Base/ResourceIndex.cs`
  - add virtual hook (e.g. `virtual IEnumerable<(string File, string Name)> ExtraScenes()` or
    `virtual IEnumerable<Entry> ExtraEntries()`) so a mount can register bundle-bound scenes;
  - scope/allowlist support (which bundles are content vs dependency-only) and cache key
    including build hash + scope.
- `Unity/Code/Base/Loaders/MapLoader.cs`
  - accept multiple `SerializedFile`s (base + persistent + chunks) or add a composite
    scene loader; reuse `StaticGeometry` per file.
- `README.md`: add BONELAB row under Unity.

### Mount skeleton

```csharp
namespace Unity.Bonelab;

public sealed class Mount : GameMount
{
    public override string Ident => "bonelab";
    public override string Title => "BONELAB";
    public override long? SteamAppId => 1592190;
    protected override string DataFolder => "BONELAB_Steam_Windows64_Data";

    internal override IEnumerable<string> BundleFiles( BaseFileSystem files )
    {
        // StreamingAssets/aa/StandaloneWindows64: root *.bundle plus scoped group folders
        // (e.g. bonelab*_spawnables_*, bonelab*_avatars_*, bonelab*_levels_*, deduped_assets_*)
        ...
    }

    internal override Material CreateMaterial( string path, MaterialData data ) =>
        ShaderName( data.Shader ) switch
        {
            // "Universal Render Pipeline/Lit" and friends fall through to base
            _ when IsCustomBonelabShader( ... ) => BonelabMaterial.Create( this, path, data ),
            _ => base.CreateMaterial( path, data )
        };
}
```

## 5. Milestones

Status: **M0 done · M1 done · M2 done · M3 done (polish ongoing) · M4 done · M5 done (static maps, all 29 levels)**

### M0 — Recon & scope (informs everything after)
- Dump BONELAB layers and physics collision matrix from `globalgamemanagers` using
  `Data.CollisionMask` / TagManager to define `IsPassable`.
- Histogram of material → shader names over the 1,057 deduped materials; pick top custom
  shaders and their textures/properties.
- Decode `catalog_BONELAB.json` key/bucket tables: map pallet barcodes/titles/preview GUIDs
  to bundle folders; confirm level title list (29 campaign + 5 core).
- Inspect one level's base/persistent/chunk scenes: transforms, bounds, whether chunks are
  world-space, which layers hold geometry vs blockers/triggers.
- Verify `AudioData` offsets on a 2021.3 clip (PCM SFX); flag any Vorbis clips to skip.
- Pick a smoke-test subset (e.g. 5 spawnables + `fast` avatar + `gunrange` level).

### M1 — Scale-safe infrastructure
- Lazy bundle streams in `UnityData`; duplicate-safe `packed`.
- Scoped bundle selection (content bundles + deduped dependencies, root monoscripts/builtin
  shaders); cache bundle directory scans if cold index is too slow.
- Resource index cache keyed on catalog build hash + selected groups.
- Diagnostic logging (bundle count, entry count, cold vs cached mount time, peak memory).
- **Exit**: mount completes on the smoke subset without fd exhaustion; second mount is fast;
  existing Little Kitty / Rust mounts unaffected.

### M2 — First spawnable props in Sandbox
- Mount selected `bonelab*_spawnables_*` prefabs → models in spawn menu.
- Validate hierarchy, LODs, colliders/rigidbody, materials (URP Lit through base
  `StandardMaterial`), textures (incl. Crunch), and naming.
- **Exit**: 5–10 BONELAB props spawn in Sandbox with correct look and collision.

### M3 — Full props, sounds, shader pass
- All 818 spawnables (+ preview meshes) and their dependency bundles.
- `BonelabMaterial` translations for the top custom shaders (litmas family, unlit,
  translucent, particles, skyboxes); unsupported shaders log once and fall back.
- Mount PCM SFX/ambience/monodiscs; titles/barcodes from catalog metadata; surface mapping
  from physics material names to s&box surfaces.
- **Exit**: broad prop coverage, no missing-texture/material errors in log; launch/mount
  time acceptable; README row added.

### M4 — Avatars / characters
- Mount the 21 `bonelab*_avatars_*` avatar bundles as characters/prefabs
  (`bonelabcontent` 19 + `bonelabcore` 2).
- Check skinned meshes, humanoid rigs, materials on avatars; ragdoll generation via
  `GenerateRagdolls` / `ConfigureBodies` if useful.
- **Exit**: avatars appear as characters/models; no animator-clip requirements (BONELAB
  avatars are IK-driven and ship almost no locomotion clips).

### M5 — Maps (hardest, after props/avatars)
- Scene discovery hook: register level bundles as `Kind.Scene`.
- Multi-scene assembly per level: base + persistent + chunk scenes statically combined
  (or base + selected chunks first).
- Map hooks: passable layers, hidden/blocker layers, player starts, sky/ambient via
  `ConfigureSky`, reflection probes, lights, audio sources.
- Map titles from known level list (`01descent` Descent, `02bonelabhub` BONELAB Hub,
  `03longrun` Long Run, `04minedive` Mine Dive, `05biganomaly`, `06streetpuncher`,
  `07sprintbridge04`, `08magmagate`, `09moonbase`, `10monogonmotorway`, `11pillarclimb`,
  `12biganomalyb`, `13ascent`, `14home`, `15voidg114`, `bigbonebowling`, `containeryard`,
  `droppit`, `dungeonwarrior`, `fantasyarena`, `gunrange`, `halfwaypark`, `holochamber`,
  `mirror`, `museumbasement`, `neondistrictparkour`, `neondistricttactrial`, `rooftops`,
  `tuscany`; plus 5 `bonelabcore` scenes).
- **Exit**: at least `gunrange`, `02bonelabhub`, `01descent` load with geometry, collision
  and sky; memory/size reported.

### M6 — Polish / upstream readiness
- README support table row; cleanup of debug logging; cache eviction; final pass on
  existing mounts (`build-mounts` packaging via `BuildMounts.bat` on Windows s&box staging).
- Optional: split shader work into follow-up; document unsupported features.

## 6. Progress log

- **M0 (done)**: layers/matrix, shader histogram, material property distributions and
  AudioClip compression verified against the install (see §8).
- **M1 (done)**: `AssetBundle` opens its stream per read (bundles stay closed between
  reads); `UnityData.AddBundle` no longer keeps 8k streams open, tolerates duplicate
  entries and records each file's source bundle; `GameMount.ShaderName` reads a Shader
  object's `m_ParsedForm.m_Name` when ScriptMapper has no entry (BONELAB's bundle shaders);
  added `GameMount.IsModelSource` and `GameMount.IndexRevision` (index cache key now
  `v14.{revision}`); `Unity.Bonelab.Mount` enumerates `BONELAB_monoscripts` +
  `BONELAB_unitybuiltinshaders` + `bonelabcontent`/`bonelabcore` spawnable bundles +
  `deduped_assets_*` (skips level/chunk scenes, preview meshes, backlot, settings).
  Cold mount ~1.7s; cached remount ~0.10s; 5,674 resources indexed from ~7.9k bundles.
- **M2 (done)**: smoke subset (alarmclock, balloon, benchwoodena, barrelmetala, 1911,
  baseball, batterya, ammoboxmedium, apolloblue) verified in the editor: models load
  (`error=False`), materials map to textures (`g_tColor`/`g_tNormal`), rendered screenshots
  of Apollo, bench, barrel, alarm clock, baseball, ammo box, battery and 1911 look correct.
- **M3 (done, polish ongoing)**: all 818 `bonelabcontent` + `bonelabcore` spawnables
  indexed as top-level models (812 unique Model resources; deduped prefabs are no longer
  exposed); all 812 load with 0 errors / 0 bad materials (1,220 materials seen); 235 PCM
  audio clips mounted; `BonelabMaterial` maps `SLZ/*` and `Universal Render Pipeline/*`
  shaders: `_BaseMap`/`_MainTex`, `_BaseColor`, `_BumpMap`/`_BumpScale`,
  `_MetallicGlossMap` (gloss map), `_OcclusionMap`, LitMAS emission (`_EMISSION_ON`,
  `_Emission`, `_EmissionColor`), translucency (`_Surface`, render queue, keywords),
  additive, alpha test (`_AlphaClip`/`_ALPHATEST_ON`), backfaces (`_Cull`). README row
  added (Models ✅, Sounds ⚠️ PCM only, Materials ⚠️ custom shaders beyond LitMAS/URP fall
  back to standard shader). Remaining polish: more custom shaders (Lux skin, holograms,
  decals, particles), non-PCM audio, per-item titles (none exist in catalog).
- **M4 (done)**: `bonelabcontent_avatars_assets_avatar` (19) + `bonelabcore_avatars_assets_avatar`
  (2) are included; 21 avatar prefabs mount as `characters/` models alongside the
  spawnables (833 models total, `IndexRevision = 3`). All avatar models load with 0 errors
  and 80–204 bones; editor screenshots of `char_Fast`, `char_Strong` and `char_tall` show
  correct skinned meshes, materials and proportions (6 ft scale). BONELAB avatars are
  IK-driven and ship with no locomotion clips, so animations remain unsupported; NPC AI
  is out of scope.
- **M5 (in progress)**: level bundles (`bonelabcontent_levels_scenes_level`,
  `_persistentscenes`, `_chunkscenes`) are parsed; `ExtraMaps()`/`CreateMap()` and a
  multi-file `MapLoader` assemble a level from its Logic scene plus persistent/chunk
  scenes. Smoke-tested `gunrange` (`IndexRevision = 4`, `MapFilter` currently restricts
  to `gunrange`): loads in ~5s into a 234-object SceneFile (static batches, props, 86
  lights, 1 `Spawn`). Spawn markers: BONELAB names them `PlayerMarker` / `Player Marker`
  (and duplicate location helpers); `IsPlayerStart` matches those and `info_player_start`.
  BONELAB lights are mostly baked (`isBaked`, `m_Lightmapping = 2`) with a black ambient
  probe. Baked lighting now comes from the map's real Unity lightmaps: the loader reads
  mesh UV1, renderer `m_LightmapIndex` / `m_LightmapTilingOffset`, and each scene's
  `LightmapSettings` color/direction references. Static-batched `Combined Mesh` UV1 is
  already atlas-packed, so only non-batched renderers receive the retained lightmap
  scale/offset; applying it twice caused the visible dark/light wall patches.
  `standard.shader` samples the BC6H HDR
  color and BC7 direction maps with UV2, applies Unity's `DecodeDirectionalLightmap`
  (converting the Unity Y-up direction vector to s&box Z-up axes), and adds albedo ×
  baked radiance while keeping the surface lit so realtime **non-baked** lights still
  apply. BONELAB's BC7 direction maps are opaque RGB (alpha is always 1), so the packed
  directional scale is unavailable; the half-Lambert factor is clamped to `[0, 1]` and
  the alpha divisor to `>= 0.25` so bright HDR lightmap spots cannot amplify into white
  concrete. Baked lights are no longer recreated as realtime lights (hub 391→1, gunrange
  90→1, minedive 1309→0-ish). Non-baked lights use `MapRealtimeLightScale = 1` rather
  than the baked fallback `MapLightScale = 0.2`; this restores Halfway Park's sun
  contrast. Dynamic/unlightmapped props still need a small nearby fill-light/probe pass
  later.
  Material fix: BONELAB's LitMAS `_MetallicGlossMap` is a **MAS** texture (R = metallic,
  G = AO, B = smoothness, A unused). `standard.shader` gained `GlossMapIsMAS`; shader
  routing uses the shader-bundle stem (`ShaderKey`), because bundle Shader objects don't
  match ScriptMapper names. The `fluorescence` shader path now uses
  `_FluorescenceTint` when `_AlbedotoFluorescence` is enabled and preserves its MAS
  texture, restoring Apollo's orange body material.
- **M5 (done, polish ongoing)**: all 29 `bonelabcontent` levels enabled
  (`MapFilter = null`, `IndexRevision = 5`): mount cold ~4.9s → 10,827 resources
  (30 scenes incl. loose `scene_GameBootstrap`, 2,018 models, 6,210 textures,
  2,312 materials, 257 sounds; +1,185 models from scene prefab instances).
  Loaded `gunrange` (~5s, 234 GOs), `neondistricttactrial` (2.6s, 92),
  `02bonelabhub` (8.0s, 558), `03longrun` (1.8s, 130). Gunrange and hub render lit and
  matte in editor screenshots; gunrange floor collision traced; spawn point verified at
  `-1909.4, 689, 0`.
- **Sky walls / holowall (done, runtime recompiled from local install)**: BONELAB puts
  most skyboxes on physical meshes using `SLZ/Holographic Wall` / `Holographic Wall
  Simple` (bundle stems `holographicwall`, `holographicwallsimple`). No BONELAB shader
  source or bytecode is checked in. The mount ships only generic tooling: it reads the
  Shader object's type tree and compressed platform subprograms from the owner's local
  install (`UnityShaderBlob`), extracts DXBC on the client, decompiles the pixel program
  with the sandboxed MIT `DXDecompiler`, repairs generated HLSL widths (`BonelabDxbcHlsl`),
  and emits a Slang `ISurface` that compiles through `Shader.CompileAsync` into s&box's
  client-local cache (`BonelabRuntimeShader`). Material constants come from Unity's
  per-material cbuffer metadata; texture registers are bound to the material's named
  properties; s&box surface inputs replace Unity's stripped global transforms, camera,
  time and light constants.
  - The runtime path covers the `holographicwall*` family (`holographicwall`,
    `holographicwallsimple`, `holographicwallcubelayer`); other custom shaders still use
    the generic standard material, and failed local recompiles fall back to that material.
    `FixWidths` preserves texture sample coordinate vectors while narrowing destination
    lanes (DXBC scalar samples otherwise produced `i.Sample(tex, r0.x)`), selects source
    swizzle components by destination lane, and restores `_sat` clamps (the missing
    `Mad_sat` clamp let the HDR blue Holo noise factor go negative and tinted stars red).
    Runtime material textures use `g_t*` surface field names so API-version legacy
    prefixing binds `g_tCubeBG`, `g_tEmissionMask`, and `g_tEmissionNoisePattern`
    correctly. Simple/CubeLayer Holo layouts feed world position in TEXCOORD0 and UV in
    TEXCOORD3; the full HoloWall layout feeds normal/tangent/bitangent and world position
    in TEXCOORD3/4/5 plus UV in TEXCOORD8.
  - Decompiler compatibility fixes are kept in `Code/ThirdParty/DXDecompiler`: missing
    RDEF/null guards, operand modifiers (negation/abs), `rsq` emitted as `rsqrt` instead
    of `normalize`, simplified enum descriptions, and sandbox-safe numeric unions.
    License/notice: `Code/ThirdParty/DXDecompiler/LICENSE`, `Unity/ThirdPartyNotices.txt`.
  - The holowall surface keeps the emission cubemap × panel-mask contribution and
    guards box-projection divisions. Unity's unavailable probe/SH lighting inputs can
    become non-finite and poison the emission (black patterned strips at grazing angles).
  - `skycubemap` materials (`Skybox_baking`, haze skyboxes) become real
    `shaders/unity/sky.shader` materials so `SkyBox2D` accepts them (it rejects other
    shaders and falls back to the default day sky).
  - Material roughness: BONELAB stores smoothness, sbox roughness. The standard shader
    inverts it (`Roughness = 1 - Smoothness`, with gloss maps as
    `Roughness = 1 - (1 - baseRoughness) * glossSmoothness`; LitMAS MAS maps use the
    blue smoothness channel with a base of 0). Only actual PBR shaders (`litmas*`, URP,
    `lit`/`simplelit`/`parallax*`/`l1tsubsurfaceparallax`/`m3_surface_textured`, ...)
    read `_Smoothness`/`_Glossiness`/`_Metallic`. Decompiling `sheenfuzz` confirmed it is
    a fuzzy diffuse shader with no smoothness/metallic inputs; its material's
    `_Smoothness = 0.737` is stale data. Non-PBR shaders now default to roughness 0.9 and
    metalness 0 (grass verified at roughness 0.90, matte).
  - Verified across all 29 maps: 27 distinct map materials compile and bind non-null
    runtime textures (11/11 `holographicwallsimple`, 15/15 `holographicwall`, 1/1
    `holographicwallcubelayer`). The Hub's `skyWall_Nebulae_blues` renders its
    `Space_Nebula_BlueRed_Equirect_With_Star_Maks` cubemap after remounting, and
    `halfwaypark` retains its working `local_skywall_halfwaypark.vmat` path. Remaining:
    `simpleskybox`/`skygradient` mesh sky shaders still generic; broader custom-shader
    coverage and more accurate Unity built-in uniform mapping; non-PCM audio; scene
    streaming.
- **Terrain (done, basic)**:
  - New `Formats/Terrain.cs` (`TerrainDataInfo`, `TerrainLayerData`, class ids 156, 218,
    154, 1953259897) and `Loaders/TerrainBuilder.cs`; `MapLoader` visits
    `ClassId.Terrain`.
  - Reads heights (513², 16-bit; **0..32766 maps to 0..1**, fixed from 65535), `m_Scale`
    (100×16×110 m for Halfway Park), layer refs, splat alpha texture (`SplatAlpha 0`,
    RGBA = layer weights 0..3), turns each terrain into 32-cell chunks (mesh + collision
    via `PhysicsBodyBuilder.AddMesh`).
  - New `Unity/Assets/shaders/unity/terrain.shader`: 4 albedo + 4 normal layers, splat
    blend, per-layer tile size/offset and diffuse remap; UV is local metres.
  - Verified on Halfway Park: grass slope renders, collision trace hits terrain, trees
    sit close to the ground. Grass colour differs from mesh grass because BONELAB's data
    does: terrain layer `TL_GrassGrid` uses `floor_grass_vibrant` (mean RGB 115,146,58),
    mesh material `mat_grid_Grass_05m` uses `floor_grass_d` (96,101,53).
  - Not yet: terrain grass/details/trees (throws `NotSupportedException` and skips the
    terrain), holes, and non-4-layer splat sets.
- **Material roughness pass**: verified smoothness→roughness inversion in
  `standard.shader`; restricted `_Smoothness`/`_Glossiness`/`_MetallicGlossMap` to actual
  PBR shaders after decompiling `sheenfuzz` (grass is matte diffuse; stale `_Smoothness`
  was making grid grass mirror-like). `mat_grid_Grass_05m` now emits roughness 0.90.
  Still to do: per-shader mappings for other SLZ custom shaders (particles, holograms,
  decals, Lux skin/hair, sheen/fuzz rim) where the generic standard shader is only an
  approximation.
- **Map collision, trees & navigation (done, 2026-12-22)**:
  - Collision layers now follow BONELAB's actual solid set (0, 6, 7, 10, 12, 13, 15,
    21, 23, 25). Previously layers 21/23/25 were skipped, removing stair steps
    (`NoFootBall`, layer 25), stair ramps (`FeetOnly`, layer 23) and `GlassCollider`
    (layer 21). Verified Halfway Park stairs: smooth collision trace 2.06 m → 3.0 m over
    the `ramp_2x2x1_stairs_11` ramp; trackers/triggers/sockets/UI still pass through.
  - Physics trees: `IsMapPhysicsBody` detects tree parts (LODGroup root with kinematic
    base + dynamic jointed bodies). Tree bodies are built as real s&box bodies from
    their original Rigidbodies (`DIRT` keyframed; `TRUNK`/`LEAVES` dynamic, mass 100,
    damping 0.15, gravity), no longer baked into static collision. Batched `DIRT`
    submeshes are added through the static visual path so the dirt mound renders while
    the collider is a keyframed body.
  - `JointData` now reads ConfigurableJoint translation modes and SlerpDrive
    (spring/damper/max force); `MapLoader` skips fully-unconstrained joints and maps
    spring-driven ball joints to `BallJoint.Motor = TargetRotation`. s&box's motor
    frequency is angular (rad/s), so frequencies are `sqrt(spring / effectiveInertia)`
    using estimated COM inertia (reduced inertia for dynamic-dynamic pairs): tree trunk
    ≈ 12.59/2.10, leaves ≈ 15.18/2.53. Play test: 5000 impulse bends trunk ~14° and
    settles upright in ~1.5 s; rest pose 0.1° tilt.
  - `HideOnAwake` authoring helpers are hidden. `NavBlocker` objects (6 Halfway Park,
    35 Monogon Motorway) become real `NavMeshArea` blockers (`IsBlocker = true`,
    capsule volume from the original mesh/transform) instead of rendering the orange
    `navmeshgizmo` capsule. `MapNavMesh` on the map World starts navmesh generation in
    game when no baked navdata exists; editor/play verification: Halfway Park 6 areas,
    Monogon Motorway 35 areas, navmesh bounds populated, `MapNavMesh` present.
  - LOD filtering now also follows ancestor `LODGroup`s so tree body models use only
    their LOD0 art mesh. Fixed shared `AddStaticVisual` refactor to keep batched static
    level meshes.
  - Terrain holes are read from `TerrainData.m_Heightmap.m_Holes` (512×512 bytes, 0 =
    hole) and skipped by the terrain render/collision chunk builder. Halfway Industrial
    Park doorway/room no longer has terrain clipping through it.
  - Map browser thumbnails: 29 valid 1280×720 PNGs generated with the engine's
    `mount_generatethumb` command into `Unity/Mounts/bonelab/thumbs/maps/<scene>.scene.png`;
    `SboxBuild BuildMount.BuildThumbs` compiles them to hashed `.vtex_c` on mount build.
  - **Map direction, buttons and elevators (done 2026-12-22)**: `MapLoader` now maps
    single-limited-axis ConfigurableJoints to `SliderJoint` (limits, target, spring,
    damping) and keeps zero-anchor joints attached to a connected moving body at their
    current offset (e.g. the button mounted on Halfway Park's Cart). Map rigidbodies
    use their serialized Unity mass. `MapLogic` parses VoidLogic `PowerSource`,
    `ButtonNode`, `ToggleNode` and `EventAdapter` plus `Cart` scripts, stores the graph
    in a serialized `MapLogicRunner`, and rebuilds it on scene start. `MapButton`
    implements `Component.IPressable` (E/use), detects physical displacement with
    low/high thresholds, and is tagged `bonelab_button` with a collision-ignore rule
    against static world geometry (`bonelab_static`) so buttons slide freely in their
    housings instead of colliding with the tower/pole. `MapCart` drives the slider
    target between start and end transforms for `GoForward`/`GoBackward`/`Go`/`Launch`.
    Verified Halfway Park: cart starts at the bottom, elevator button rides with it, E
    toggles floors, side call buttons trigger via the toggle graph, and a dynamic striker
    physically compresses and triggers a button. Descent and Mine Dive carts start at
    rest and their cart-mounted buttons follow the cart; Descent's cart moves on E.
    Still unsupported: `CartMultiStop` (BONELAB Hub), `DoorControl`, most logic-gate
    nodes, and non-cart event targets (SFX, level jumps, achievements, SetActive).
  - **CrateSpawner prefab content**: reads the serialized barcode/query/manual fields,
    resolves barcodes through the install's pallet JSON and spawnable bundles, then
     spawns at the marker's already-converted world transform. Standard props and
     skinned content use the bundle's generated model and collision; supported firearms
     clone the mount's functional weapon prefabs. Halfway Park verified: 70 spawned,
     zero unresolved. Full Marrow prefab scripts are not Unity-compatible: NPC AI,
     vehicle controls, and spawnable-specific interactions still need s&box equivalents.

## 7. Risks / unknowns

- **Cold index time & memory** across 8,329 bundles — mitigated by scope tiers, lazy
  streams and disk cache; measure in M1.
- **Map assembly** — additive chunk streaming is runtime-driven; static merge may include
  far-away chunks (size) or miss runtime-placed content. Fallback: base/persistent only,
  or curated chunk allowlist.
- **Custom shader semantics** (litmas triplanar/lenticular/whiteboard, holographic, decals)
  don't map 1:1 to s&box standard material; expect fallbacks.
- **Audio** — mixed PCM/Vorbis possible in the 1,150 deduped clips; Vorbis requires an FSB
  decoder not present in the base mount.
- **Avatars** are physics/IK rigs rather than animator-driven characters.
- **Build/test environment** — this repo builds via s&box editor / `BuildMounts.bat` on
  Windows (`FACEPUNCH_ENGINE`); Linux box can only recon or run standalone tooling.

## 8. Decisions (2026-12-22)

- **First slice**: spawnable props first — M1 (infra) → M2 (first props) → M3 (full
  spawnables/materials/sounds). Avatars (M4) and maps (M5) come after.
- **Base edits**: allowed where needed (`UnityData` lazy streams, `ResourceIndex`
  scope/scene hook/cache key, `MapLoader` multi-scene).
- **Build/test**: local Linux s&box install + `sbox-cli` may be launched freely to
  compile and test the mount project.
- **First prop scope**: smoke subset (~5–10 spawnables) first, then all 818
  `bonelabcontent` + `bonelabcore` spawnables.
- **Naming**: raw prefab/asset names plus catalog `PALLET_BARCODE` metadata where available;
  ignore `backlot_*` SDK/test bundles.
- **Bundle scope (M1)**: all `bonelabcontent`/`bonelabcore` content bundles +
  `deduped_assets_*`, excluding level/persistent/chunk scenes until M5; cache the index.

## 9. M0 recon results (done, 2026-12-22)

### Layers (TagManager, 32 layers)
`0 Default, 1 TransparentFX, 2 Ignore Raycast, 3 ObserverTrigger, 4 Water, 5 UI, 6 Fixture,
7 (unnamed), 8 Player, 9 NoCollide, 10 Dynamic, 11 (unnamed), 12 EnemyColliders,
13 (unnamed), 14 (unnamed), 15 Interactable, 16 Decaverse, 17 Deciverse, 18 Socket,
19 Plug, 20 (unnamed), 21 PlayerAndNpc, 22 (unnamed), 23 FeetOnly, 24 Feet, 25 NoFootBall,
26 EntityTracker, 27 BeingTracker, 28 ObserverTracker, 29 EntityTrigger, 30 BeingTrigger,
31 Background`

Physics collision matrix (32×32) is at offset **68** in the `PhysicsManager` object (not
60 as the base `UnityData.CollisionMask` assumes for newer Unity): layer 7 collides with
everything; `ObserverTrigger`/`EntityTracker`/`BeingTracker`/`ObserverTracker`/
`EntityTrigger`/`BeingTrigger` only collide with their partner layer; `NoCollide`,
`Decaverse`/`Deciverse`, `Socket`/`Plug`, `FeetOnly` etc. are trigger/constraint layers.
Base `CollisionMask` will need a field-position fix or a 2021.3 path.

Candidate passable layers once level scenes are inspected: 3, 9, 16–19, 21–30 (verify
against geometry layers in M5). Solid world is likely 0/6/7/10/12/13/15.

### Shader histogram (1,057 deduped materials, 90 shaders)
| count | shader |
|---:|---|
| 641 | `SLZ/LitMAS/LitMAS Standard` |
| 61 | `Universal Render Pipeline/Lit (PBR Workflow)` |
| 46 | `SLZ/Mod2x` |
| 34 | `SLZ/LitMAS/LitMAS Triplanar` |
| 18 | `Lux URP/Human/Skin (...Posespace Impacts)` |
| 15 | `SLZ/Additive HDR` |
| 11 | `SLZ/LitMAS/LitMAS Vertex Color AO` |
| 10 | `Universal Render Pipeline/Particles/Lit (Particles)` |
| 10 | `SLZ/LitMAS/LitMAS Posespace` |
| 9 | `Hidden/Shader Graph/FallbackError` |
| 8 each | `SLZ/Decal Lit Parallax`, `SLZ/Holographic Wall Simple`, `SLZ/Additive Hologram with Depth` |

Top 5 cover ~79%; LitMAS family is ~66%. `LitMAS Standard` properties are URP-Lit shaped:
`_BaseMap`, `_BumpMap`, `_DetailMap`, `_EmissionMap`, `_MetallicGlossMap`; `_BaseColor`,
`_EmissionColor`; `_Metallic`, `_Smoothness`/`_Glossiness`, `_BumpScale`, `_Cutoff`,
`_Cull`, `_Surface`; keywords `_DETAILS_ON` (356), `_EMISSION_ON` (87). Base
`StandardMaterial` already reads the core slots; `BonelabMaterial` needs emission
(`_EMISSION_ON`/`_Emission`), double-sided, translucent and LitMAS detail handling.

### Catalog
`catalog_BONELAB.json`: 20,059 keys, 17,665 entries, 16,645 internal ids, 8,324 bundle ids.
Keys are 32-hex GUIDs, relative bundle paths (`<group>/<name>_<hash>.bundle`), and
`PALLET_BARCODE:...`. No human pallet titles found in the catalog; bundle/prefab names are
the available display names (e.g. `Cartridge - 12G`).

### Spawnable sample
`bonelabcontent_spawnables_assets_spawnable/12gcartridge.bundle` contains one prefab
`Cartridge - 12G` (`Assets/_SLZPackages/Prefabs/Weapons/Projectiles/Cartridge - 12G.prefab`):
Rigidbody (0.1 kg), CapsuleCollider, MeshFilter/MeshRenderer, 6 MonoBehaviours
(`SLZ.Marrow.FirearmCartridge`, ...), 6 externals (`BONELAB_monoscripts` + deduped bundles).
Static asset names come from prefab/GameObject names.

### Audio
Confirmed PCM path: sample clip `1911_clicks1` is mono 44.1 kHz 16-bit,
`m_CompressionFormat = 0` (PCM), FSB5 mode 2.

## 10. Open questions

1. Use prefab/asset names for v1 (no pallet titles in the catalog), or also decode
   `PALLET_BARCODE` metadata for titles?
2. For maps (later): merge all chunks per level, or start with base + persistent only?
3. Build/test: can the local Linux s&box install/sbox-cli be used to compile and test the
   Unity mount project, or is verification on a Windows s&box staging machine?
4. Include the small `backlot_*` SDK test content, or ignore it?

## 14. BONELAB 1911 weapon (bonelab-weapons branch, 2026-12-22)

- Added mount prefab registration hook `GameMount.AddExtraResources` and BONELAB registers
  three generated prefabs via `Bonelab1911PrefabLoader`:
  - `mount://bonelab/entities/weapons/1911.prefab` (tag `weapon`, metadata Title "1911",
    Group "BONELAB", PreviewModel `models/handgun_1911.vmdl`)
  - `mount://bonelab/entities/weapons/parts/1911_vm.prefab` (first-person model)
  - `mount://bonelab/entities/weapons/parts/1911_wm.prefab` (third-person world model)
- `Bonelab1911Weapon : BaseCombatWeapon` provides semi-auto fire (`WantsPrimaryAttack =
  Input.Pressed("attack1")`), 7-round magazine, 9mm pistol reserve ammo (`ammo/9mm.ammo`),
  1200 RPM delay, BONELAB gunshot/dry-fire/mag-out/mag-in sounds loaded from the mounted
  `sounds/1911_*.vsnd` files, and standard hitscan ballistics (22 dmg, 6000 range, spread
  bloom). Weapon prefab root has `ModelCollider` + `Rigidbody` and a `standalone_wm`
  BaseWeaponModel child; view/world prefabs use BaseWeaponModel + SkinnedModelRenderer +
  `BonelabWeaponLoader`, which loads `models/handgun_1911.vmdl` asynchronously and wires
  it into the renderer and collider.
- Muzzle/eject attachments converted from the original 1911 prefab FirePoint/EjectPoint
  (sbox local (4.26, 0, 0.35) and (-1.106, 0, 0.319)); viewmodel offset (16, -5, -3.5).
- Verified in play (Halfway Park): prefab loads, world model renders with the yellow-slide
  BONELAB 1911 look, inventory pickup equips `Bonelab1911Weapon`, creates viewmodel/world
  model on hold_R, firing decrements clip 7->6, reload restores 7 and consumes reserve,
  and all weapon model references (muzzle, eject, flash, brass, tracer) resolved.

### 14.1 Original 1911 slide clips, authored sbox arm animgraph blend and clean preview (2026-12-23)

- **Yellow VR hint blocks removed**: `Mount.IsMarker` marks `mat_highlight_gun_helper`, so
  `ModelSource` drops the helper renderers (the original 1911 prefab marks them through
  `chargingHelperHighRes`/`magazineHelperHighRes` on `SLZ.Marrow.Gun`). `handgun_1911.vmdl`
  is body-only. Because the runtime thumbnail cache key includes only `PreviewModel` path,
  a new clean full model `models/1911_preview.vmdl` is generated and used as the 1911
  prefab's `PreviewModel`, so old cached thumbnails (with blocks) are invalidated.
- **Real 1911 animations**: the prefab's Animator references the `Gun1911`
  `AnimatorOverrideController`, which overrides the base gun states with
  `1911_SlidePull` (2.7KB), `1911_SlideReturn` (3.7KB) and `1911_SlideLocked` (2.5KB).
  `polySurface1` local X is animated: SlidePull neutral `0.0133` -> pulled `-0.0259`
  (3.92cm travel, 1.543in), SlideReturn reverse, SlideLocked held at `-0.0242`.
  `SlideFireCurve`/`SlideReturnCurve` (deduped_assets_curvedata) shape fire retract/return
  at `PrimaryDelay = 60/1200 = 0.05s` per phase. `BonelabWeaponViewModel` evaluates these
  original clips/curves directly and applies the delta to the split `slide` part. Firing
  retracts/extends the slide; the last round locks it back; empty reload releases it on
  the reload timeline.
- **Split part models**: `Bonelab1911PartModelLoader` builds `models/1911_body`,
  `1911_slide`, `1911_hammer`, `1911_trigger` and `1911_preview` from the original
  `handgun_1911` prefab (`Mount.OnModel` captures its root ObjectRef); all remain in gun
  model space and drive independent renderers on the weapon prefab.
- **Hidden first-person arms rig + authored sbox 1911 animation**: the first-person arms
  mesh (`weapons/shared/first_person/v_first_person_arms_human.vmdl`) runs sbox's authored
  `weapons/colt1911/animations/colt1911.ag` graph directly (idle grip, recoil, reload,
  empty-reload slide rack, dry fire) but the arms mesh is not drawn (`RenderOptions` all
  off; renderer stays enabled so animation keeps ticking). `BonelabHiddenFirstPersonArms`
  owns this setup and parent-to-`hand_R` attachment so other BONELAB weapons can reuse it
  without per-gun hand retargeting. `OnDeploy`/`OnAttack`/`OnReloadStart` set `b_empty`,
  `reload_duration` (weapon's `ReloadTime`) and let `BaseWeaponModel` trigger
  `b_deploy`/`b_attack`/`b_reload`/`b_reload_finish` on the arms renderer.
- **BONELAB 1911 seated in the hidden animated hand**: the BONELAB 1911 gun root is
  parented to the hidden arms rig's animated `hand_R` bone (so the gun keeps the authored
  sway/recoil/reload tilt with no arms drawn). `BonelabFirstPersonGrip` holds the shared
  right-hand handle reflection/scale math; `Bonelab1911Data.GunInHand` is computed from the
  prefab's `Eder22_gripPoint`, BONELAB Glock pose[0] `rightArtHandle` (reflected from Unity
  hand space into sbox `hand_R`, scaled 1.3x for the larger sbox hand mesh) and a
  `GripAlignment` rotation around the grip point that removes the ~9 deg pitch/~11 deg roll
  offset so the barrel and sights line up with the authored 1911 hold (measured <0.5 deg
  relative to camera in idle). The procedural BONELAB magazine drop/insert and slide
  release still run on the 1.4s reload timeline, with mag-out/mag-in/slide-release sounds
  scheduled at 0.28/0.64/0.80 (weapon hooks cover proxies). The authored empty reload
  brings the hidden left hand to the slide while the procedural locked slide releases.
- **BONELAB sounds on the 1911**: gunshot (3 variants), dry-fire clicks (3), grab,
  magazine remove/insert and slide release all load from `mount://bonelab/sounds/1911_*.vsnd`
  (verified all 11 SoundFile loads succeed in play).
- **Hotbar icon + spawn thumbnail cache fix**: `BonelabIconLoader` decodes an embedded PNG
  white silhouette (`BonelabWeaponIcons` -> `textures/weapon_1911_icon.vtex`) and the 1911
  assigns it to `DisplayIcon` in `OnAwake` (prefab assignment does not serialize a runtime
  texture). `Mount.AddExtraResources` now drops stale `thumb:` cache entries for the weapon
  prefab path and preview model variants (`FileSystem.Cache.Remove`) so the spawn menu icon
  regenerates from `1911_preview.vmdl` without the yellow helper blocks; the existing
  in-memory `thumb:` texture in the running editor was refreshed via
  `ResourceLibrary.RebuildThumbnailAsync`. Verified: clean gold/black 1911 thumbnail, valid
  DisplayIcon, and default `ReloadTime = 1.4s`.
- **Earlier procedural hands replaced**: per-bone `SetBoneTransform` finger/arm posing
  from BONELAB hand poses (`HandFrame`/`PoseSpec`/2-bone IK) was removed after visual
  review showed it did not wrap the grip naturally.
- **Crosshair**: simple four-tick cross + centre dot (`DrawCrosshair`), white when
  `CanPrimaryAttack()`, red otherwise. Ammo remains `ammo/9mm.ammo`.
- Verified in play (Halfway Park): clean thumbnail render, idle two-hand pose, fire slide
  movement sampled (0 -> -1.54in -> 0), last-shot lock (-1.48in), partial reload magazine
  drop/insert + hand follow, empty reload lock/release (-1.48 -> 0), and compile clean.

### 14.2 Generic BONELAB firearm serializer + full firearm roster (2026-12-23)

- **Data-driven generic weapons**: added `BonelabFirearmCatalog` (31 firearms baked from
  BONELAB prefabs: key/title/model root/category/hold type/ammo/clip size/sounds/RPM/
  fire mode/damage/spread). `BonelabFirearmPrefabLoader` generates a weapon prefab,
  `<key>_vm.prefab` (hidden authored arms rig + gun model attached to `hand_R`) and
  `<key>_wm.prefab` (third-person model) per catalog entry. Weapon/VM/WM share the
  existing `BonelabHiddenFirstPersonArms` rig and `BonelabWeaponLoader`; the gun's grip,
  FirePoint and EjectPoint transforms are read from the original BONELAB prefab hierarchy
  by `BonelabGunRigReader` (SceneNode already converts to sbox inches/X-forward/Z-up).
- **Idle alignment**: generic `GunInHand` = grip point + BONELAB right-hand handle mapped
  through `BonelabFirstPersonGrip`, with per-grip rotation compensation
  `δ = G * G_1911⁻¹ * δ_1911` so every gun sits level in the hidden 1911 hand pose;
  M1 Garand (model faces -X) gets a 180 deg yaw correction. Verified in play: all 31
  prefabs build/load, barrels point forward and guns sit upright around
  camera-local (12, -4, -2); M9/590A1/AKM fire and reload correctly, all 69 referenced
  BONELAB sound clips load.
- **Roster (31 new + 1911)**: M9, P350, PT-8 Alaris, Eder22, Eder22 Training, Gruber,
  MP5 + 5 MP5K variants, UMP, Uzi, Vector, PDR-C, AKM, M16 + 4 variants, MK18 + 6
  variants, M1 Garand, 590A1, M870, M4. Clip sizes come from BONELAB MagazineData
  (1911 7, M9 15, P350 12, Eder22 15, Gruber 20, PT-8 15, AK 30, M16/MK18/MP5/UMP/Uzi
  30, Vector 25, PDR-C 20, M1 Garand 8, shotguns 5-6). Sounds are the exact per-weapon
  BONELAB GunSFX clip sets. Hotbar icons use category silhouettes for now (pistol reuses
  the 1911 icon; rifle/SMG/shotgun silhouettes embedded); spawn-menu thumbnails use each
  weapon's clean model root as PreviewModel.
- **Standalone duplicate fix**: the weapon root `standalone_wm` model is hidden while
  equipped (`BonelabFirearmWeapon`/`Bonelab1911Weapon` toggle it on equip/holster;
  `BonelabWeaponLoader.EnableRenderer=false` for the standalone renderer) so it only
  shows when the weapon is unheld/dropped, not at the player's feet.
- **Magazines**: `BonelabGunRigReader` also reads each gun's `InsertTarget` (whose local
  +Y runs down the magwell). `BonelabFirearmPrefabLoader` adds the original BONELAB
  magazine model (`Mag_M9`, `Mag_M16`, `mag_AK`, `mag_MP5`, etc.) as a child renderer on
  the standalone, view and world gun models. Magazine orientation/offset comes from the
  model's bounding-box axes (`MagLongAxisX`, top/bottom extents) and the gun prefab's
  `InsertTarget`: long guns anchor the mag top near the magwell and hang it down; pistols
  and grip-fed SMGs anchor the mag base just below the grip. The roll was flipped so
  curved AK/MP5 mags curve forward. Shotguns (tube-fed) and M1 Garand (internal clip) have
  no detachable mag model.
- **Hip placement**: viewmodel guns are shifted in camera space by category after the
  hidden hand animation: SMG (-4, -2, -0.7), rifle/shotgun (-5, -2.3, -0.4). This brings
  the gun closer, further right and lower, so the stock drops off the bottom-right of the
  screen instead of covering a quarter of the view.
- **ADS scrapped**: the experimental procedural aim-down-sights code (camera zoom,
  crosshair hide, view-space aim blend) was removed - it required too much per-gun sight
  tuning to be reliable.
