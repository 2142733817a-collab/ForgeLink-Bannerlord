# Changelog

## 0.5.72 — Shared static navigation mesh

- The host and guests can take turns editing the scene's static navmesh. Request access from the navigation toolbar or the room panel. Both controls are disabled for everyone else while someone is editing.
- Switching tools or finishing in the room panel sends the last change. The room waits for the host to apply and verify the mesh before handing off. An incomplete upload is discarded if the editor loses its connection.
- Transfer vertex positions, edge and face topology, IDs, costs and flags. Verify the complete mesh after applying it in the native editor. Preserve unconfirmed local work on a failed reconnect.
- Check for packets that arrive during the last guest exit scan before closing the session. Keep recovery enabled for an unconfirmed departure.
- Use the same build on every computer. See the [verification report](docs/导航网格同步验证.md) for the two-PC test, compatibility and limits.

## 0.5.71 — Terrain height and material sync preview

- Raise, lower and smooth existing terrain with the editor's brushes. ForgeTools sends the resulting signed height samples after the brush is released. Smoothing runs once on the originating editor.
- Keep height and paint transfers independent. The two can overlap in the same area. Conflicting edits to the same sample stay local pending resolution. Reject incomplete shared edges and four-node corners.
- Update the editable grid and the scene terrain before rebuilding normals. Verify both copies, restore the previous heights on a failed write when the scene is still available, and preserve material weights and placed flora.
- Track unconfirmed height edits across reconnects to the same open scene. Coordinate both streams with host saves, guest departures and the final sync before leaving.
- Report height and material status separately in all eight interface languages. Reject incomplete FLR2 vegetation files during map transfer.
- Install **0.5.71** on every participant's PC. Use a saved scene with matching resources. Changing terrain dimensions or layer definitions while connected is unsupported. See the [verification report](docs/地形高度同步验证.md).

## 0.5.70 — Terrain paint preview

- Preserve a complete guest paint batch when its sender disconnects while the host is editing. Merge when the host becomes idle and retain the last acknowledged baseline for reconnects.
- Let other guests finish a round when one editor is busy or cancels. Retry pending work in the next round and ignore late frames from cancelled requests.
- Reuse unchanged terrain nodes during paint scans and keep bitwise checks for changed weights. Terrain height editing remains local.
- Resolve relative installer paths from the current PowerShell location after changing directories. Add an installation regression test for this case.
- All participants must run the same build.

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

