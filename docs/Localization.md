# Translating ForgeTools

## Choosing a language

Open the autosave dialog and choose a language in the first list. Click OK and restart the editor. Each machine stores its own choice in **Modules/ForgeTools/AutoSave/Language.txt**. The file contains one code. If the menu is hard to find, close the editor and edit that file directly. Use **auto** for the Windows display language. An unsupported Windows language falls back to English.

The [language table and editor screenshots](../README.md) show the menu name in each language. Disable the standalone EditorChinese translation and autosave components when using the integrated version.

## Updating a translation

- [ForgeTools.tsv](../src/ForgeLink.Editor/Languages/ForgeTools.tsv) contains the extension's captions, tooltips and messages. Its columns are Simplified Chinese, English, Russian, Japanese, Korean, French, German and Spanish. The first column also identifies the message in the source code.
- The other files in [Languages](../src/ForgeLink.Editor/Languages/) cover common native editor text. Each row contains a context, the original English text and its translation. An asterisk is a shared context. Preserve the context and original text. Leave unknown technical properties in English until their meaning is clear.
- English uses the editor's original labels. The Simplified Chinese native dictionary comes from [EditorChinese](../third_party/EditorChinese/zh-CN.tsv) with [two additional entries](../src/ForgeLink.Editor/EditorChinese.extra.tsv).
- Save tables as UTF-8 with tab separators. Keep one row per key. Retain Qt substitutions such as **%1**. Keep every numbered field in a progress message, including **{0}** and **{1}**. You can change their order to suit the language.
- Keep verbs short on buttons. Put detailed instructions in the tooltip. Check a long scene name and a long word without spaces. Display wrapping must preserve the underlying map, room code, chat, player name and asset identifiers.

## Checking layout

Run the [build and test commands](../README.md) with the path to your local Modding Kit. The isolated Qt test uses a disposable copy of the tables and emits its screenshot directory. It checks language selection, cancel and confirm behavior, restart, narrow labels, progress numbers and editable fields. The native menu test also checks the recording timer while resizing.

For a visual check, open a **copy** of a saved scene. Inspect the top menu, autosave dialog, room panel and PRT inspector. Check the room instructions before joining, then try copying an empty room code. Verify that the hint changes language and that the room does not grow horizontally. Confirm the tooltip or status bar shows the full action when a compact caption is used.

Preview 2 was checked with Bannerlord v1.5.7 and Steam Modding Kit build 26566104. The same editor DLL as the published ZIP was used for each language.

| Panel | What to check | Result across all eight languages |
| --- | --- | --- |
| Autosave | Open settings, then cancel | 384 pixels wide |
| Room | Check the initial instructions and try to copy an empty room code | 420 pixels wide, both messages localized |
| PRT inspector | Expand the ForgeTools controls and compare each caption to the available button width | All 80 captions fit |
| 850-pixel menu | Check the folder action before recording and with sample times of 00:38 and 01:42:57 | All 24 menus fit without overflow |

Display scaling and fonts can change these measurements. The editor sometimes logged a graphics device reference warning on shutdown, including in a control run without ForgeTools. The final eight runs all exited with code 0. These UI checks do not cover a live Steam session between separate PCs.
