# Meta App

A portable Windows app with several tools in one window, in English and Vietnamese:

- **Albums**: view and download image albums from web pages
- **Rename Invoices**: names Vietnamese e-invoices (XML, PDF, HTML, ZIP) by date, number and more
- **Invoices to Excel**: checks invoices, adds them up and saves them to Excel
- **System Monitor**: CPU, memory, disks and network, also as a small window on top

## Use it

Download `MetaApp.exe` from [Releases](https://github.com/doson280897/meta_app/releases) into a folder of its own and start it. Nothing is installed. Settings and data are kept in the `data` folder beside it. Needs 64-bit Windows 10 or 11.

## Work on it

Needs the .NET 10 SDK.

| Command | What it does |
|---|---|
| `test.bat` | Checks the logic |
| `build.bat` | Makes `dist\MetaApp.exe` |
| `release.bat` | Publishes a new version on GitHub |

- `Core`: settings, languages, backup, updates and other shared parts. Vietnamese texts are in `Core/Texts.Vietnamese.cs`.
- `Tools`: one folder for each tool. New tools are added in `Core/ToolCatalog.cs`.
- `tests`: use only invented invoices here, never real ones.
