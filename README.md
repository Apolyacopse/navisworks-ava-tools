# AVA Tools for Navisworks

Exports everything in a Navisworks model to Excel, IFC and DWG / DXF. A free add-in for Navisworks Manage 2027.

![A demo building and the words: Your Navisworks model. As Excel, IFC and DWG.](docs/ava-tools-for-navisworks.png)

[Watch the video (78 seconds, with voice and subtitles)](docs/ava-tools-for-navisworks.mp4). It shows an invented demo project.

## What you get: one ribbon tab, "AVA Tools"

| Button | Does |
|---|---|
| **Export Category Parameters** | One Excel workbook: a sheet per category (or all on one sheet), one row per element, every property as Navisworks shows it. Bill of quantities, Type Catalogue with a 3D picture of every type, data quality findings, value counts, and a Checks sheet |
| **Export to IFC** | IFC4 or IFC4.3 with classes, types, storeys, systems, base quantities, property sets, colours and the element GUIDs. Repeated shapes are stored once |
| **Export to DWG / DXF** | 3D meshes, one layer per category, blocks for repeated objects, and an Excel register of every element. DXF is built in; DWG needs AutoCAD (not LT) or the free ODA File Converter on the PC |
| **Export Selection Tree** | The Selection Tree with its levels, to Excel |
| **DataTools Link Table** | A workbook that Navisworks DataTools can link back to the elements |
| **Colour by Category** | One colour per category with a legend, and back again |
| **Transparency** | Transparency for the selected items, and back to the original values |
| **Properties Browser** | A pane with every property and value of the selection or the model |

Models from Revit, IFC, DWG and other sources are supported. "Select All" selects the file in Navisworks, not the elements: the
exports open files, layers and groups for you.

## Install

You need Navisworks Manage 2027 and the [.NET 10 SDK](https://dotnet.microsoft.com/download). No administrator rights are needed for the add-in.

1. Install the SDK: `winget install --id Microsoft.DotNet.SDK.10 -e`
2. Download this repository (**Code > Download ZIP**) and unzip it.
3. Close Navisworks and double-click `Deploy.cmd`. It builds the add-in against the API on your PC and copies it to
   `%APPDATA%\Autodesk\ApplicationPlugins\CategoryParameterExport.bundle`.
4. Start Navisworks and open the **AVA Tools** tab.

To remove it: `powershell -ExecutionPolicy Bypass -File .\Deploy.ps1 -Uninstall`

There is no ready-made installer yet: the add-in is compiled against the Navisworks API, which is not part of this repository.

## Before you rely on it

| Topic | State |
|---|---|
| Navisworks versions | Written for and used in Navisworks Manage 2027 only |
| Real use | Export Category Parameters and Export to IFC were compared element by element on one HVAC sample model of 2,627 elements (version 1.22.1). Version 1.22.3 itself has only had the tests below |
| Not checked yet | DWG / DXF files opened in AutoCAD, IFC files linked in Revit, and large models that do not come from Revit |
| Your model | The exports read values and change nothing. Colour by Category and Transparency set overrides in the open file, as the Navisworks commands do |
| Values | Properties are written as Navisworks shows them. Totals and converted lengths are marked as calculated |
| Bill of quantities | The unit per category (m, m², pcs) is a default of the tool, listed on the Method sheet. Check it against your own rules of measurement |
| IFC classes | Taken from the model where it states one, otherwise from an editable mapping file. Categories without a line become proxies and are listed |
| Speed | One run in Navisworks: an HVAC sample model of 2,627 elements in 1.3 s to Excel, including 23 type pictures |
| Language | English window. Property tabs are recognised by their English names |

Found a problem? Open an issue with your Navisworks version and the `.log.txt` file that is saved next to the export. Remove
project names from it first.

## Tests

The plugin's own code runs on a stand-in for the Navisworks API; separate programs then read the results.

```bash
S=/tmp/ava; N="-c Release"
for p in Stub.csproj ComInterop/ComInterop.csproj ComBridge/ComBridge.csproj; do dotnet build tests/NavisApiStub/$p $N -o $S/stub; done
dotnet build src/CategoryParameterExport/CategoryParameterExport.csproj $N -p:NavisworksDir=$S/stub -o $S/plugin
export DOTNET_ROLL_FORWARD=Major
dotnet build tests/WalkBench/WalkBench.csproj $N -o $S/wb
dotnet $S/wb/WalkBench.dll tests/fixtures/rules.tsv --sources $S/sources && python3 tests/IfcCheck/sources_oracle.py $S/sources
dotnet $S/wb/WalkBench.dll --demo $S/demo      # the demo building of the video: Excel, IFC and DXF
```

Needed: the .NET 10 SDK, and Python 3 with `ifcopenshell`, `ezdxf` and `openpyxl`.

## Licence

[MIT](LICENSE). Not affiliated with or endorsed by Autodesk. Navisworks, Revit and AutoCAD are trademarks of Autodesk, Inc.
