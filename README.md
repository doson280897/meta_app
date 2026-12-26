# Meta App

A portable Windows app with several tools in one window, in English and Vietnamese:

- **Albums**: view and download image albums from web pages
- **Create Images**: makes realistic pictures from a description in any language, on this PC. It suggests the model that fits the hardware
- **Rename Invoices**: names Vietnamese e-invoices (XML, PDF, HTML, ZIP) by date, number and more
- **YouTube**: watch with your account or as a guest
- **NhacCuaTui**: listen to music from nhaccuatui.com with your account
- **Invoices to Excel**: checks invoices, adds them up and saves them to Excel
- **Invoice Products**: lists the products of all your PDF and XML invoices, with the columns you choose
- **System Monitor**: CPU, memory, graphics card, video memory, disks and network, also as a small window on top

## Use it

Download `MetaApp.exe` from [Releases](https://github.com/doson280897/meta_app/releases) into a folder of its own and start it. Nothing is installed. Settings and data are kept in the `data` folder beside it. Needs 64-bit Windows 10 or 11.

Create Images downloads what it needs into `data\ai` when you ask for it: [stable-diffusion.cpp](https://github.com/leejet/stable-diffusion.cpp) and [llama.cpp](https://github.com/ggml-org/llama.cpp) (both MIT), and the models [Z-Image Turbo](https://huggingface.co/Tongyi-MAI/Z-Image-Turbo) and Qwen3 4B (both Apache 2.0).

## Work on it

Needs the .NET 10 SDK.

| Command | What it does |
|---|---|
| `build.bat` | Makes `dist\MetaApp.exe` |

To publish a new version:

1. Raise `<Version>` in `App/MetaApp.csproj`.
2. Write what's new in `CHANGELOG.md`, under a heading with the same number. The app shows it in the update window.
3. Push to `main`. GitHub builds the app and creates the release.

- `App`: the window with the main page, Settings, Help and updates. `ToolCatalog.cs` lists the tools.
- `Core`: settings, languages, backup, updates and other parts that all tools share.
- `Tools`: one project for each tool, which becomes a DLL of its own. All DLLs are packed into the one exe.

To add a tool, make a project in `Tools` with a class that extends `ToolModule`, and add it to `App/MetaApp.csproj` and `App/ToolCatalog.cs`. Its Vietnamese texts are in its own `Vietnamese.cs`.
