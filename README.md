# VB.NET Go to Definition

A VS Code extension that jumps to the definition of a VB.NET symbol with **F12** or a **middle click**.

## Installation

You need **VS Code Desktop 1.105 or later** and the **.NET 10 SDK** available on your PATH. Run `dotnet --list-sdks` to check your installed SDKs.

1. Download the VSIX from the [latest GitHub release](https://github.com/Fraisdo/vscode-vbnet-definition/releases/latest).
2. In VS Code, open the **Extensions** view. From the **…** menu, select **Install from VSIX…** and choose the downloaded file.
3. Open the folder containing your `.vbproj` in a trusted workspace, then open a `.vb` file.

You can also install the VSIX from a terminal in your downloads folder. Use the filename of the version you downloaded.

```powershell
code --install-extension ./vbnet-definition-1.0.1.vsix
```

## Usage

| Action | How to use it |
| --- | --- |
| Go to Definition with the keyboard | Place the cursor on the symbol and press **F12**. |
| Go to Definition with the mouse | **Middle-click** the symbol. |

The extension works with VS Code’s built-in Visual Basic language mode and with **VB.NET Grammars and Snippets**.

## Features

- Jump to variable, type, property, and method declarations in the same file or elsewhere in the project.
- Resolve overloads, namespaces, and project references through Roslyn and MSBuild, including navigation from VB.NET to C# source in a referenced project.
- Resolve definitions using unsaved changes in open files.
- Navigate within a standalone `.vb` file without a `.vbproj`.

Navigation requires the declaration’s source file. Decompiled views of compiled libraries are outside the extension’s scope.

## Troubleshooting

- **Middle-click scrolls or triggers another action.** In your VS Code settings, check that the `[vb]` or `[vbnet]` block uses `"editor.mouseMiddleClickAction": "ctrlLeftClick"` and `"editor.scrollOnMiddleClick": false`.
- **A project definition is missing.** Check that the folder containing the `.vbproj` is open and look at the **VB.NET Definition** channel in the **Output** panel. If MSBuild reports missing dependencies, run `dotnet restore` from the project folder. Then run **VB.NET Definition: Reload Projects** from the Command Palette.

## Build the VSIX

With the .NET 10 SDK and Node.js installed, run these commands from the repository root.

```powershell
dotnet publish server/VbDefinition.csproj -c Release -o backend
npx --yes @vscode/vsce package --no-dependencies --skip-license
```
