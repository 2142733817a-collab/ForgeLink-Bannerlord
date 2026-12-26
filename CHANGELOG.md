# Changelog

## Unreleased

- Resolve relative installer paths from the current PowerShell location after changing directories. Add an installation regression test for this case. The Preview 2 download is unchanged.

## 0.5.69-i18n.2 — Multilingual preview 2

- Keep the localized room instructions visible on first launch. Route the menu startup diagnostic to the log file.
- Add 74 messages for room codes, Steam connections, map transfers, recovery, material sync and saving before disconnecting.
- Preserve player names that match control captions. Display progress, retry counts and transfer speeds in the selected language.
- Shorten recording folder labels in Russian and German. When the timer would push the last menu item off the bar, keep the full recording time in the status tip.
- Include screenshots of the autosave dialog, room panel and PRT inspector across eight languages.
- Keep module and network compatibility at 0.5.69. AI assistant in development.

## 0.5.69-i18n — Multilingual preview

- Add English, Russian, Japanese, Korean, French, German and Spanish alongside Simplified Chinese. Pick a language in the autosave dialog and restart the editor. Auto follows Windows.
- Localize ForgeTools controls and common editor captions. Keep identifiers, editable fields and network messages independent of the language selection.
- Fit compact controls using Qt font metrics. Keep room codes and chat content unchanged. Use the original editor text where no native translation is available.
- Keep the module and network version at 0.5.69. Match the same package on all PCs. Some advanced editor labels and diagnostic messages are still untranslated.
- AI assistant in development.

## 0.5.69 — Initial public preview

- Host Steam editing rooms for up to six participants, transfer a saved scene copy and synchronize shared objects and surface painting.
- Protect solo and collaborative work with idle-aware saves, host-managed saves and backup history.
- Bake PRT lighting on the GPU, manage probes and restore the previous bake.
- AI assistant in development.
- Include Simplified Chinese editor captions. Target Bannerlord v1.5.7 and Modding Kit build 26566104.

Terrain height synchronization is unavailable. Validate live Steam sessions on separate machines before production use.

