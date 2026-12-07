WTT-Clothing and Gear (CAG) is the WTT-Armory equivalent for clothing mods, adding new high-quality Clothing, Armor, and Headgear to the game, all of which is friendly to the style of Tarkov's existing assets. 

The mod contains a large variety of Clothing and Gear from (mostly) real designs, all of which has been balanced.

## SPT 5.0 development

Build with the .NET 10 SDK and WTT-CommonLib 4.0.0 from the sibling `WTT-CommonLib` checkout or NuGet. Use a CommonLib build with the `PrefabOrName` compatibility fix for the December 3 SPT prerelease.

```powershell
dotnet build WTT-CAG.sln -c Release
```

Builds stage the CAG client under `Build/BepInEx/plugins` and the server under `Build/SPT_Runtime/user/mods`. To install both as part of the build, pass `-p:DeployToSpt=true --artifacts-path Build/obj/deploy`. Set `SptRoot` to the install's absolute path if the project is outside its `Development` directory. The install must already have the matching CommonLib server mod.

The WikiLinks adapter has a separate build. Pass `-p:WikiLinksAssemblyPath=<compatible DLL path>` when building its project directly.

Rebuild the thermal shader bundle with Unity `6000.5.7f1`. The script verifies the Windows DX11 shaders before copying the bundle into the client project.

```powershell
.\tools\thermal-bundle\Build-ThermalBundle.ps1 -UnityEditor 'F:\Unity\Editor\6000.5.7f1\Editor\Unity.exe'
```

The gear bundles use the shader and shared material object IDs from the SPT 5.0 game archives. For older CAG bundle exports, use `tools/asset-bundle/repair_legacy_bundle_references.py` with UnityPy 1.25.4 to generate updated copies in a separate directory. The script takes the game’s `EscapeFromTarkov_Data/StreamingAssets/Windows` directory, the exported bundle directory, and the output directory.

# GALLERY
<img width="893" height="916" alt="2026-07-3116-31_1" src="https://github.com/user-attachments/assets/f20ba721-017e-45d5-a018-a933588c3dd2" />
<img width="893" height="916" alt="2026-07-3116-31_2" src="https://github.com/user-attachments/assets/099ab32d-e718-4145-bc00-eb04498ef8e6" />
<img width="893" height="916" alt="2026-07-3116-31_0" src="https://github.com/user-attachments/assets/808dff3e-e2ce-4fd2-b08e-8585e4d85f4f" />
<img width="893" height="916" alt="2026-07-3116-31_3" src="https://github.com/user-attachments/assets/dc025b02-bd06-492c-926c-e9e5c743a651" />
