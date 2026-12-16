# BIMinFormation

**English** | [Português](README.pt-BR.md)

Revit add-in for IFC information inside Revit: for the project, the spatial elements and each element, it shows every
field the IFC schema defines for the entity, how the Revit exporter writes it, and writes the values to the parameters
the exporter reads. `.ids` files ([buildingSMART IDS 1.0](https://github.com/buildingSMART/IDS)) are optional: with
them, the add-in highlights what they require and checks the model and the IFC against them. The interface is
available in English and Brazilian Portuguese.

![The Data window: the fields of a door, with what the specifications require and their status](docs/images/data.png)

> **Beta.** The add-in is tested by automated suites in Revit 2026 and 2027, but it has not been used on real projects
> yet. Please report problems in [Issues](https://github.com/dglsdws/BIMinFormation/issues).

## What it does

- **Data**: one window with three tabs, **Project**, **Spatial** (site, building, storeys, spaces) and **Elements**
  (entity → type → element tree). For the chosen item, every field of its entity in the IFC schema, with where the
  exporter takes it from; filters **Required**, **Pending** and **All**; classification (entity, predefined type,
  codes); copy and paste between items; link a field to another Revit parameter; color the view by what is pending.
  The window follows the Revit selection.

  ![The model colored by what is pending](docs/images/colored-view.png)

- **Pre-validation** (with `.ids`): checks the specifications on the model before exporting (pass, fail, to check) and,
  with **Check in the IFC**, exports a temporary IFC and evaluates the specifications on it. Writes pending items as
  CSV, BCF and a report.

  ![Pre-validation: each specification, its elements and why they fail](docs/images/prevalidation.png)

- **Export IFC**: the IFC file is written by Revit's own IFC exporter, not by the add-in. The add-in's window sets
  up that exporter and runs it: IFC version, IFC4 view (Design Transfer or Reference), a base configuration of the
  project, a **Clean export** option that keeps only the property sets the specifications ask for, and the destination
  file. **Advanced options...** opens the Revit export window with that setup.

  ![The Export IFC window](docs/images/export.png)

- **Settings**: the `.ids` source (a file or a folder), the target IFC schema, language and theme, and maintenance
  (profile import and export, cleaning the add-in's parameters).

The add-in only reads the `.ids` files; it never changes them, and it never saves the `.rvt`.

## Versions

- Revit 2026 and 2027.
- IFC2X3, IFC4 and IFC4X3_ADD2 (IFC 4.3 with quantities, IFC4x3 Design Transfer View).

## Install

Download `BIMinFormation-<version>-setup.exe` from the [releases](https://github.com/dglsdws/BIMinFormation/releases)
page and run it with Revit closed. It installs for your user (no administrator rights) and asks for which Revit versions;
uninstall it from Settings > Apps. The first time Revit starts, choose "Always Load" when it asks about the unsigned
add-in. There is also a `.zip` to install by copying a folder (instructions inside).

## Build from source

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download) (Windows).
2. Build for the Revit year (`2026` or `2027`):

   ```powershell
   dotnet build src\BIMinFormation.Revit\BIMinFormation.Revit.csproj -c Release -p:RevitVersion=2027
   ```

3. With Revit closed, copy from `src\BIMinFormation.Revit\bin\R2027\Release\<framework>\` (`net8.0-windows`
   for 2026, `net10.0-windows` for 2027) to `%AppData%\Autodesk\Revit\Addins\2027\`:
   `BIMinFormation.addin` into the year folder and the `.dll` files into a `BIMinFormation\` subfolder.

## License

MIT, © 2026 Douglas W. Santos. See [LICENSE](LICENSE).

The official Portuguese names and definitions of the IFC 4.3 properties and classes in
`src/BIMinFormation.Ids/Text/bsdd-pt-BR.txt` come from the buildingSMART Data Dictionary (bSDD), © buildingSMART
International, under [CC BY-ND 4.0](https://creativecommons.org/licenses/by-nd/4.0/), unchanged; they are not
covered by the MIT license.
