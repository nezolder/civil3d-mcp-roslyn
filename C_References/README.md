# C# References for Civil 3D Plugin

This directory should contain copies of the following DLLs from your Civil 3D installation.

## Required DLLs

Copy these from your Civil 3D installation directory (typically `C:\Program Files\Autodesk\AutoCAD 2025\`):

| DLL | Purpose |
|-----|---------|
| `accoremgd.dll` | AutoCAD Core Managed |
| `AcDbMgd.dll` | AutoCAD Database Managed |
| `acmgd.dll` | AutoCAD Managed |
| `AecBaseMgd.dll` | AEC Base Managed |
| `AeccDbMgd.dll` | Civil 3D Database Managed |
| `AecPropDataMgd.dll` | AEC property sets (compile check of the recipes only; the plugin does not reference it) |

## Without Civil 3D (CI, cloud containers)

`node scripts/fetch-autodesk-references.mjs` takes the same six files from Autodesk's public NuGet
packages (`AutoCAD.NET` 25.0.1, `AutoCAD.NET.Core` 25.0.0, `AutoCAD.NET.Model` 25.0.0,
`Civil3D.NET` 13.7.1175). The versions and the SHA-256 of every package and file are fixed in the
script, so a changed download is refused, and a file already here that differs (a copy from an
installation) is kept. The packages carry Autodesk's ObjectARX and Civil 3D .NET API SDK licence
agreements, which allow copies used to develop applications for Civil 3D; they are compiled against
here and never shipped (the release package refuses them).

## Instructions

1. Navigate to your Civil 3D installation directory
2. Copy the DLLs listed above into this `C_References/` directory
3. Build the plugin with `dotnet build` from the `plugin/Civil3dMcpPlugin/` directory

> **Note**: These DLLs are proprietary Autodesk files and must NOT be committed to version control.
> They are already excluded by `.gitignore`.
