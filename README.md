# Tooliko

Called Meta App until version 0.2.18.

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

Download `Tooliko.exe` from [Releases](https://github.com/doson280897/tooliko/releases) into a folder of its own and start it. Nothing is installed. Settings and data are kept in the `data` folder beside it. Needs 64-bit Windows 10 or 11. To remove the app, delete the exe and that folder.

Create Images downloads what it needs into `data\create-images` when you ask for it: [stable-diffusion.cpp](https://github.com/leejet/stable-diffusion.cpp) and [llama.cpp](https://github.com/ggml-org/llama.cpp) (both MIT), a language model that writes the prompts (Qwen3 4B in a version that others changed to refuse less, Apache 2.0; the standard one can be chosen instead), and the picture model you choose: [Z-Image Turbo](https://huggingface.co/Tongyi-MAI/Z-Image-Turbo) or FLUX.1 schnell (Apache 2.0), Qwen-Image 2.1 (research and non-commercial use, in versions for graphics cards with 4, 8, 12 and 24 GB; [Casual Snapshot Realism](https://huggingface.co/kstathop/Casual-Snapshot-Realism) for everyday photos, Apache 2.0, comes when it is turned on) or Stable Diffusion 1.5 (CreativeML Open RAIL-M).

| Folder in `data\create-images` | What is in it |
| --- | --- |
| `models` | Picture models. Your own files can be put here, and appear in the app |
| `text_encoders`, `vae` | Files that belong to the picture models |
| `prompt_writers` | The language model for prompts |
| `programs` | The two engines |
| `settings.json` | Which files are in use |

It can also use model files that are already on the PC, as `.safetensors` or `.gguf`: Stable Diffusion 1.5 and 2, SDXL, FLUX.1, Z-Image and Qwen-Image 2.1. For the last three, the text encoder and VAE can be chosen as well. What isn't chosen is downloaded. The files for Qwen-Image 2.1 have a license for research and non-commercial use.

## Code signing policy

`Tooliko.exe` has no certificate that Windows knows yet, so Windows can warn about it when you start it for the first time. The project applied to SignPath Foundation, which signs open source programs, on 30 December 2026. If it is accepted: free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Only the `Tooliko.exe` that GitHub built from the source code in this repository is signed.
- Committers and reviewers: [doson280897](https://github.com/doson280897)
- Approvers: [doson280897](https://github.com/doson280897)
- Privacy policy: [PRIVACY.md](PRIVACY.md)

Updates inside the app are already protected by a signature of their own, see "Work on it".

## License

[MIT](LICENSE). The parts that others made have [licenses of their own](THIRD-PARTY-NOTICES.txt).

## Work on it

Needs the .NET 10 SDK.

| Command | What it does |
|---|---|
| `build.bat` | Makes `dist\Tooliko.exe` |

To publish a new version:

1. Raise `<Version>` in `App/Tooliko.csproj`.
2. Write what's new in `CHANGELOG.md`, under a heading with the same number. The app shows it in the update window.
3. Push to `main`. GitHub builds the app and creates the release.
4. Run `pwsh sign.ps1` when the release is there. It signs the file that GitHub built, with a key that only this PC has. The app doesn't offer a version without a signature. A new PC needs a key of its own: see `sign.ps1`.

- `App`: the window with the main page, Settings, Help and updates. `ToolCatalog.cs` lists the tools. `themes` has one picture for each color theme in `Core/Appearance.cs`.
- `Core`: settings, languages, backup, updates and other parts that all tools share.
- `Tools`: one project for each tool, which becomes a DLL of its own. All DLLs are packed into the one exe.

To add a tool, make a project in `Tools` with a class that extends `ToolModule`, and add it to `App/Tooliko.csproj` and `App/ToolCatalog.cs`. Its Vietnamese texts are in its own `Vietnamese.cs`.
