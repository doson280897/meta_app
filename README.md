# Tooliko

Called Meta App until version 0.2.18. Those versions can't update by themselves any more: download `Tooliko.exe` instead, and put it into the same folder.

A portable Windows app for several tools in one window, in English and Vietnamese. It comes without tools: you choose the ones you need in its Tool library, and each is downloaded, updated and removed by itself. For each tool you can follow the latest version or keep an older one.

- **Albums**: view and download image albums from web pages
- **Create Images**: makes realistic pictures from a description in any language, on this PC. It suggests the model that fits the hardware
- **Rename Invoices**: names Vietnamese e-invoices (XML, PDF, HTML, ZIP) by date, number and more
- **YouTube**: watch with your account or as a guest
- **NhacCuaTui**: listen to music from nhaccuatui.com with your account
- **Invoices to Excel**: checks invoices, adds them up and saves them to Excel
- **Invoice Products**: lists the products of all your PDF and XML invoices, with the columns you choose
- **Compare Coupa and Fast**: shows which invoices are missing or different between Coupa and the accounting program Fast
- **Calculate PIT**: the income tax that is withheld from freelancers, from the payment requests in Fast, checked against invoices, bank payments and the ledger
- **System Monitor**: CPU, memory, graphics card, video memory, disks and network, also as a small window on top

## Use it

Download `Tooliko.exe` from [Releases](https://github.com/doson280897/tooliko/releases) into a folder of its own and start it. Then choose your tools. Nothing is installed. Settings, tools and data are kept in the `data` folder beside it. Needs 64-bit Windows 10 or 11. To remove the app, delete the exe and that folder.

On the main page, the tools are in groups. "Auto" sorts them by what they are for. With "My groups" you drag them into groups of your own.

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

- Only the `Tooliko.exe` and the tools that GitHub built from the source code in this repository are signed.
- Committers and reviewers: [doson280897](https://github.com/doson280897)
- Approvers: [doson280897](https://github.com/doson280897)
- Privacy policy: [PRIVACY.md](PRIVACY.md)

Updates inside the app and the tools are already protected by a signature of their own, see "Work on it".

## License

[MIT](LICENSE). The parts that others made have [licenses of their own](THIRD-PARTY-NOTICES.txt).

## Work on it

Needs the .NET 10 SDK.

| Command | What it does |
|---|---|
| `dotnet run --project App` | Starts the app with all tools from the source code, without downloading them |
| `build.bat` | Makes `dist\Tooliko.exe` |
| `build-tools.bat` | Makes the packages of all tools in `dist\tools` |

The app and each tool have a version of their own. To publish something new:

1. Raise `<Version>` in `App/Tooliko.csproj` for the app, or in the project of a tool, such as `Tools/Albums/Tooliko.Albums.csproj`.
2. Write what's new in the `CHANGELOG.md` beside it (for the app, the one in the main folder), under a heading with the same number.
3. Push to `main`. GitHub builds what has a new version. Each version of the app and of a tool gets a release of its own, such as `v0.4.1` or `Albums-v1.0.0`.
4. Run `pwsh sign.ps1` when GitHub has finished. It signs the files that GitHub built, with a key that only this PC has. The app doesn't offer anything without a signature. The signed list of all tools and their versions is `tools.list` in the newest release of the app. A new PC needs a key of its own: see `sign.ps1`.

People update the app and the tools at different times. GitHub checks with `Pack/check.ps1` that the new ones work with those that people already have, and stops if they don't. Then keep what was removed, or raise the numbers in `ToolApi` in `Core/ToolModule.cs`.

- `App`: the window with the main page, Settings, Help and updates. `LibraryView` is the Tool library, and `HomeGroups.cs` has the groups. `themes` has one picture for each color theme in `Core/Appearance.cs`.
- `Core`: settings, languages, backup, updates and other parts that all tools share. `ToolStore.cs` downloads, checks and loads the tools.
- `Web`: shows websites, for the tools that need it.
- `Tools`: one project for each package with one or more tools.
- `Shared`: libraries for several tools. `InvoiceFiles` opens and reads invoices for the three invoice tools, and comes with each of them. The app loads the newest one on the PC for all of them. When you change it, raise its version and those of the tools that need the change.
- `Pack`: makes the packages and their list.

To add a tool, copy the project of a small one, such as `Tools/YouTube`, to `Tools/<Name>/Tooliko.<Name>.csproj`, with a class `<Name>Module` that extends `ToolModule` and a `CHANGELOG.md`. It then appears in the Tool library by itself. Its Vietnamese texts are in its own `Vietnamese.cs`.
