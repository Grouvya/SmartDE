# Ember 730-frame integration audit — v19.9.187

Source: the supplied `Ember.zip` coverage index. This records every linked concept and checks that its mapped live app source exists. Archive sample data and simulated browser actions remain design references; live actions use Smart DE services.

- Design frames: 730 / 730 (IDs 1–730)
- Concept and state links: 805
- Source-mapped links: 787 / 787; every referenced source file exists.
- Detailed handler references: 100 / 100; every referenced symbol exists in its source file.
- Interaction and scaling notes: 18; these describe shared behavior concepts rather than separate screens.

| Frame | Concept or state | Live source / interaction note |
|---:|---|---|
| 1 | 01  •  Shell | `Views/TopBarWindow.xaml.cs` |
| 2 | 02  •  Desktop • widgets and fences | `Views/DesktopIconsWindow.xaml.cs` |
| 3 | 03  •  Start • search and apps | `Views/StartMenuWindow.xaml.cs` |
| 4 | 04  •  Smart DE Files | `Views/FileManagerWindow.xaml.cs` |
| 5 | 05  •  Terminal • split session | `Views/DropdownTerminalWindow.xaml.cs` |
| 6 | 06  •  WSL Control | `Views/WslControlWindow.xaml.cs` |
| 7 | 07  •  Tray • quick settings | `Views/TopBarWindow.xaml.cs` |
| 8 | 08  •  Settings | `Views/SettingsWindow.xaml.cs` |
| 9 | 09  •  Hardware Info | `Modules/HardwareInfo` |
| 10 | 10  •  Emoji Folder Icon | `Modules/EmojiFolderIcon` |
| 11 | 11  •  Anivia KM180 | `Modules/AniviaKM180Light` |
| 12 | 12  •  Flipper Login | `Modules/FlipperLogin` |
| 13 | 13  •  Workspaces | `Views/WorkspaceOverviewWindow.cs` |
| 14 | 14  •  Command palette | `Views/CommandPaletteWindow.cs` |
| 15 | 15  •  Resources | `Views/ResourceMonitorWindow.xaml.cs` |
| 16 | 16  •  Terminal tools | `Views/DropdownTerminalWindow.xaml.cs` |
| 17 | 17  •  WSL management | `Views/WslControlWindow.xaml.cs` |
| 18 | 18  •  Tray & devices | `Views/TopBarWindow.xaml.cs` |
| 19 | 19  •  Quick settings & focus | `Views/TopBarWindow.xaml.cs` |
| 20 | 20  •  Capture & clipboard | `Views/TopBarWindow.xaml.cs` |
| 21 | 21  •  Desktop & dock | `Views/DesktopIconsWindow.xaml.cs` |
| 22 | 22  •  Window management | `Views/TopBarWindow.xaml.cs` |
| 23 | 23  •  Desktop widgets | `Views/DesktopWidgetsWindow.xaml.cs` |
| 24 | 24  •  Files • navigation | `Views/FileManagerWindow.xaml.cs` |
| 25 | 25  •  Files • advanced | `Views/FileManagerWindow.xaml.cs` |
| 26 | 26  •  Settings • appearance | `Views/SettingsWindow.xaml.cs` |
| 27 | 27  •  Settings • integration | `Views/SettingsWindow.xaml.cs` |
| 28 | 28  •  System monitor | `Views/ResourceMonitorWindow.xaml.cs` |
| 29 | 29  •  Search & shortcuts | `Views/CommandPaletteWindow.cs` |
| 30 | 30  •  Hardware Info • tools | `Modules/HardwareInfo` |
| 31 | 31  •  Emoji Folder Icon • tools | `Modules/EmojiFolderIcon` |
| 32 | 32  •  Flipper Login • controls | `Modules/FlipperLogin` |
| 33 | 33  •  Setup & utilities | `Views/FirstRunSetupWindow.cs` |
| 34 | 34  •  Batch rename | `Views/BatchRenameWindow.cs` |
| 35 | 35  •  Storage analyzer | `Views/FileManagerWindow.xaml.cs` |
| 36 | 36  •  QuickLook | `Views/QuickLookWindow.xaml.cs` |
| 37 | 37  •  WSL containers | `Views/WslControlWindow.xaml.cs` |
| 38 | 38  •  WSL configuration | `Views/WslControlWindow.xaml.cs` |
| 39 | 39  •  Clipboard history | `Views/TopBarWindow.xaml.cs` |
| 40 | 40  •  Focus timer | `Views/TopBarWindow.xaml.cs` |
| 41 | 41  •  Notifications | `Views/TopBarWindow.xaml.cs` |
| 42 | 42  •  Scratchpad | `Views/TopBarWindow.xaml.cs` |
| 43 | 43  •  Wallpaper & AI | `Views/SettingsWindow.xaml.cs` |
| 44 | 44  •  Scripts & hotkeys | `Views/SettingsWindow.xaml.cs` |
| 45 | 45  •  Capture • region selected | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 46 | 46  •  Shell / First run | `Views/FirstRunSetupWindow.cs` |
| 47 | 47  •  Shell / Run | `Views/RunDialogWindow.cs` |
| 48 | 48  •  Shell / Keyboard shortcuts | `Views/ShortcutCheatsheetWindow.cs` |
| 49 | 49  •  Shell / User account | `Views/TopBarWindow.xaml.cs` |
| 50 | 50  •  Shell / Power overlay | `Views/PowerOverlayWindow.xaml.cs` |
| 51 | 51  •  Shell / Start search | `Views/StartMenuWindow.xaml.cs` |
| 52 | 52  •  Shell / Start application | `Views/StartMenuWindow.xaml.cs` |
| 53 | 53  •  Shell / Linux app menu | `Views/StartMenuWindow.xaml.cs` |
| 54 | 54  •  Shell / Admin tools | `Views/StartMenuWindow.xaml.cs` |
| 55 | 55  •  Shell / Quick launch | `Views/TopBarWindow.xaml.cs` |
| 56 | 56  •  Shell / Workspace picker | `Views/TopBarWindow.xaml.cs` |
| 57 | 57  •  Shell / Window stacker | `Views/TopBarWindow.xaml.cs` |
| 58 | 58  •  Shell / Stack layouts | `Views/TopBarWindow.xaml.cs` |
| 59 | 59  •  Shell / Media flyout | `Views/TopBarWindow.xaml.cs` |
| 60 | 60  •  Shell / Mini player | `Views/MiniMediaPlayerWindow.cs` |
| 61 | 61  •  Shell / Battery | `Views/TopBarWindow.xaml.cs` |
| 62 | 62  •  Shell / USB devices | `Views/TopBarWindow.xaml.cs` |
| 63 | 63  •  Shell / Keyboard layouts | `Views/TopBarWindow.xaml.cs` |
| 64 | 64  •  Shell / Bluetooth | `Views/TopBarWindow.xaml.cs` |
| 65 | 65  •  Shell / Pairing request | `Views/TopBarWindow.xaml.cs` |
| 66 | 66  •  Shell / Wi-Fi networks | `Views/TopBarWindow.xaml.cs` |
| 67 | 67  •  Shell / Wi-Fi connection | `Views/TopBarWindow.xaml.cs` |
| 68 | 68  •  Shell / Audio mixer | `Views/TopBarWindow.xaml.cs` |
| 69 | 69  •  Shell / Drop shelf | `Views/TopBarWindow.xaml.cs` |
| 70 | 70  •  Shell / Weather forecast | `Views/TopBarWindow.xaml.cs` |
| 71 | 71  •  Shell / Emoji picker | `Views/TopBarWindow.xaml.cs` |
| 72 | 72  •  Shell / Tray overflow menu | `Views/TopBarWindow.xaml.cs` |
| 73 | 73  •  Shell / Tray app actions | `Views/TopBarWindow.xaml.cs` |
| 74 | 74  •  Shell / Capture menu | `Views/TopBarWindow.xaml.cs` |
| 75 | 75  •  Shell / Clipboard menu | `Views/TopBarWindow.xaml.cs` |
| 76 | 76  •  Shell / Drop shelf menu | `Views/TopBarWindow.xaml.cs` |
| 77 | 77  •  Shell / Quick settings menu | `Views/TopBarWindow.xaml.cs` |
| 78 | 78  •  Shell / Focus menu | `Views/TopBarWindow.xaml.cs` |
| 79 | 79  •  Shell / Notification menu | `Views/TopBarWindow.xaml.cs` |
| 80 | 80  •  Shell / Devices menu | `Views/TopBarWindow.xaml.cs` |
| 81 | 81  •  Shell / Language menu | `Views/TopBarWindow.xaml.cs` |
| 82 | 82  •  Shell / Bluetooth menu | `Views/TopBarWindow.xaml.cs` |
| 83 | 83  •  Shell / Network menu | `Views/TopBarWindow.xaml.cs` |
| 84 | 84  •  Shell / Battery menu | `Views/TopBarWindow.xaml.cs` |
| 85 | 85  •  Shell / Volume menu | `Views/TopBarWindow.xaml.cs` |
| 86 | 86  •  Shell / Weather menu | `Views/TopBarWindow.xaml.cs` |
| 87 | 87  •  Shell / Profile menu | `Views/TopBarWindow.xaml.cs` |
| 88 | 88  •  Desktop / Desktop context | `Views/DesktopIconsWindow.xaml.cs` |
| 89 | 89  •  Desktop / Desktop item | `Views/DesktopIconsWindow.xaml.cs` |
| 90 | 90  •  Desktop / Desktop sort | `Views/DesktopIconsWindow.xaml.cs` |
| 91 | 91  •  Desktop / Desktop view | `Views/DesktopIconsWindow.xaml.cs` |
| 92 | 92  •  Desktop / Desktop new | `Views/DesktopIconsWindow.xaml.cs` |
| 93 | 93  •  Desktop / Desktop background | `Views/DesktopIconsWindow.xaml.cs` |
| 94 | 94  •  Desktop / Fence menu | `Views/DesktopIconsWindow.xaml.cs` |
| 95 | 95  •  Desktop / Fence selection | `Views/DesktopIconsWindow.xaml.cs` |
| 96 | 96  •  Desktop / Smart stack | `Views/DesktopIconsWindow.xaml.cs` |
| 97 | 97  •  Desktop / Desktop rename | `Views/DesktopIconsWindow.xaml.cs` |
| 98 | 98  •  Desktop / Web wallpaper | `Views/DesktopIconsWindow.xaml.cs` |
| 99 | 99  •  Desktop / Widget options | `Views/DesktopWidgetsWindow.xaml.cs` |
| 100 | 100  •  Desktop / Widget layouts | `Views/DesktopWidgetsWindow.xaml.cs` |
| 101 | 101  •  Desktop / Custom widgets | `Views/DesktopWidgetsWindow.xaml.cs` |
| 102 | 102  •  Desktop / Widget utilities | `Views/DesktopWidgetsWindow.xaml.cs` |
| 103 | 103  •  Desktop / Dock app | `Views/DockWindow.xaml.cs` |
| 104 | 104  •  Desktop / Dock window | `Views/DockWindow.xaml.cs` |
| 105 | 105  •  Desktop / Dock recycle bin | `Views/DockWindow.xaml.cs` |
| 106 | 106  •  Desktop / Dock folder stack | `Views/DockWindow.xaml.cs` |
| 107 | 107  •  Files / Quick access | `Views/FileManagerWindow.xaml.cs` |
| 108 | 108  •  Files / Path menu | `Views/FileManagerWindow.xaml.cs` |
| 109 | 109  •  Files / Navigation history | `Views/FileManagerWindow.xaml.cs` |
| 110 | 110  •  Files / Tab presets | `Views/FileManagerWindow.xaml.cs` |
| 111 | 111  •  Files / File menu | `Views/FileManagerWindow.xaml.cs` |
| 112 | 112  •  Files / File advanced | `Views/FileManagerWindow.xaml.cs` |
| 113 | 113  •  Files / Image tools | `Views/FileManagerWindow.xaml.cs` |
| 114 | 114  •  Files / Folder menu | `Views/FileManagerWindow.xaml.cs` |
| 115 | 115  •  Files / Folder background | `Views/FileManagerWindow.xaml.cs` |
| 116 | 116  •  Files / New file menu | `Views/FileManagerWindow.xaml.cs` |
| 117 | 117  •  Files / File sorting | `Views/FileManagerWindow.xaml.cs` |
| 118 | 118  •  Files / File view | `Views/FileManagerWindow.xaml.cs` |
| 119 | 119  •  Files / Right pane | `Views/FileManagerWindow.xaml.cs` |
| 120 | 120  •  Files / Recycle Bin actions | `Views/FileManagerWindow.xaml.cs` |
| 121 | 121  •  Files / Send to | `Views/FileManagerWindow.xaml.cs` |
| 122 | 122  •  Files / Tag selection | `Views/FileManagerWindow.xaml.cs` |
| 123 | 123  •  Files / Emoji badge | `Views/FileManagerWindow.xaml.cs` |
| 124 | 124  •  Files / Archive entries | `Views/FileManagerWindow.xaml.cs` |
| 125 | 125  •  Files / Copy conflict | `Views/FileManagerWindow.xaml.cs` |
| 126 | 126  •  Files / Transfer progress | `Views/FileManagerWindow.xaml.cs` |
| 127 | 127  •  Files / File password | `Views/FileManagerWindow.xaml.cs` |
| 128 | 128  •  Files / Checksum verification | `Views/FileManagerWindow.xaml.cs` |
| 129 | 129  •  Files / Local sharing | `Views/FileManagerWindow.xaml.cs` |
| 130 | 130  •  Files / Smart filter | `Views/FileManagerWindow.xaml.cs` |
| 131 | 131  •  Files / Filter rule | `Views/FileManagerWindow.xaml.cs` |
| 132 | 132  •  Files / New folder | `Views/FileManagerWindow.xaml.cs` |
| 133 | 133  •  Files / New file | `Views/FileManagerWindow.xaml.cs` |
| 134 | 134  •  Files / Network location | `Views/FileManagerWindow.xaml.cs` |
| 135 | 135  •  Files / Save tabs | `Views/FileManagerWindow.xaml.cs` |
| 136 | 136  •  Files / Modified date | `Views/FileManagerWindow.xaml.cs` |
| 137 | 137  •  Files / Create link | `Views/FileManagerWindow.xaml.cs` |
| 138 | 138  •  Files / Split file | `Views/FileManagerWindow.xaml.cs` |
| 139 | 139  •  Files / Duplicate files | `Views/FileManagerWindow.xaml.cs` |
| 140 | 140  •  Files / Compare and sync | `Views/FileManagerWindow.xaml.cs` |
| 141 | 141  •  Files / Text comparison | `Views/FileManagerWindow.xaml.cs` |
| 142 | 142  •  Shell / Clipboard transformations | `Views/TopBarWindow.xaml.cs` |
| 143 | 143  •  Shell / Night light | `Views/TopBarWindow.xaml.cs` |
| 144 | 144  •  Shell / Focus dimming | `Views/TopBarWindow.xaml.cs` |
| 145 | 145  •  Terminal / Terminal history | `Views/DropdownTerminalWindow.xaml.cs` |
| 146 | 146  •  Terminal / Jump bookmarks | `Views/DropdownTerminalWindow.xaml.cs` |
| 147 | 147  •  Terminal / Shell presets | `Views/DropdownTerminalWindow.xaml.cs` |
| 148 | 148  •  Terminal / Terminal tab name | `Views/DropdownTerminalWindow.xaml.cs` |
| 149 | 149  •  Terminal / Local command assistant | `Views/DropdownTerminalWindow.xaml.cs` |
| 150 | 150  •  Terminal / Terminal colors | `Views/DropdownTerminalWindow.xaml.cs` |
| 151 | 151  •  Terminal / Terminal easter egg | `Views/DropdownTerminalWindow.xaml.cs` |
| 152 | 152  •  WSL / WSL authentication | `Views/WslSudoPromptWindow.xaml.cs` |
| 153 | 153  •  WSL / WSL install | `Views/WslControlWindow.xaml.cs` |
| 154 | 154  •  Settings / Themes & Colors | `Views/SettingsWindow.xaml.cs` |
| 155 | 155  •  Settings / Desktop & Dock | `Views/SettingsWindow.xaml.cs` |
| 156 | 156  •  Settings / Windows & Tiling | `Views/SettingsWindow.xaml.cs` |
| 157 | 157  •  Settings / About Me | `Views/SettingsWindow.xaml.cs` |
| 158 | 158  •  Settings / Style presets | `Views/SettingsWindow.xaml.cs` |
| 159 | 159  •  Settings / Theme editor | `Views/SettingsWindow.xaml.cs` |
| 160 | 160  •  Settings / Hot corners | `Views/SettingsWindow.xaml.cs` |
| 161 | 161  •  Settings / GPU preferences | `Views/SettingsWindow.xaml.cs` |
| 162 | 162  •  Settings / Window rules | `Views/SettingsWindow.xaml.cs` |
| 163 | 163  •  Settings / WSL connector | `Views/SettingsWindow.xaml.cs` |
| 164 | 164  •  Settings / Tray icon settings | `Views/SettingsWindow.xaml.cs` |
| 165 | 165  •  Settings / Recovery tools | `Views/SettingsWindow.xaml.cs` |
| 166 | 166  •  Settings / Script editor | `Views/SettingsWindow.xaml.cs` |
| 167 | 167  •  Settings / Snippets | `Views/SettingsWindow.xaml.cs` |
| 168 | 168  •  Settings / Log viewer | `Views/LogViewerWindow.cs` |
| 169 | 169  •  WSL / Listening ports | `Views/WslControlWindow.xaml.cs` |
| 170 | 170  •  WSL / Systemd services | `Views/WslControlWindow.xaml.cs` |
| 171 | 171  •  WSL / USB devices | `Views/WslControlWindow.xaml.cs` |
| 172 | 172  •  WSL / Packages | `Views/WslControlWindow.xaml.cs` |
| 173 | 173  •  WSL / Startup commands | `Views/WslControlWindow.xaml.cs` |
| 174 | 174  •  WSL / Shared environment | `Views/WslControlWindow.xaml.cs` |
| 175 | 175  •  WSL / Processes | `Views/WslControlWindow.xaml.cs` |
| 176 | 176  •  WSL / System logs | `Views/WslControlWindow.xaml.cs` |
| 177 | 177  •  WSL / Distribution actions | `Views/WslControlWindow.xaml.cs` |
| 178 | 178  •  Resources / Listening ports | `Views/ResourceMonitorWindow.xaml.cs` |
| 179 | 179  •  Resources / Startup apps | `Views/ResourceMonitorWindow.xaml.cs` |
| 180 | 180  •  Resources / Storage cleanup | `Views/ResourceMonitorWindow.xaml.cs` |
| 181 | 181  •  Hardware / CPU | `Modules/HardwareInfo` |
| 182 | 182  •  Hardware / GPU | `Modules/HardwareInfo` |
| 183 | 183  •  Hardware / Memory | `Modules/HardwareInfo` |
| 184 | 184  •  Hardware / Storage | `Modules/HardwareInfo` |
| 185 | 185  •  Hardware / Motherboard | `Modules/HardwareInfo` |
| 186 | 186  •  Hardware / Network | `Modules/HardwareInfo` |
| 187 | 187  •  Hardware / Peripherals | `Modules/HardwareInfo` |
| 188 | 188  •  Hardware / Processes | `Modules/HardwareInfo` |
| 189 | 189  •  Hardware / Health | `Modules/HardwareInfo` |
| 190 | 190  •  Hardware / Benchmark | `Modules/HardwareInfo` |
| 191 | 191  •  Hardware / OS | `Modules/HardwareInfo` |
| 192 | 192  •  Hardware / Hardware search | `Modules/HardwareInfo` |
| 193 | 193  •  Hardware / Compact HUD | `Modules/HardwareInfo` |
| 194 | 194  •  Hardware / Hardware tray | `Modules/HardwareInfo` |
| 195 | 195  •  Hardware / Hardware toolbar | `Modules/HardwareInfo` |
| 196 | 196  •  Anivia / Keyboard hardware | `Modules/AniviaKM180Light` |
| 197 | 197  •  Anivia / Keyboard options | `Modules/AniviaKM180Light` |
| 198 | 198  •  Anivia / About keyboard | `Modules/AniviaKM180Light` |
| 199 | 199  •  Flipper / Registered keys | `Modules/FlipperLogin` |
| 200 | 200  •  Flipper / Authentication | `Modules/FlipperLogin` |
| 201 | 201  •  Flipper / Proximity | `Modules/FlipperLogin` |
| 202 | 202  •  Flipper / Diagnostics | `Modules/FlipperLogin` |
| 203 | 203  •  Flipper / Backup & recovery | `Modules/FlipperLogin` |
| 204 | 204  •  Flipper / Appearance | `Modules/FlipperLogin` |
| 205 | 205  •  Flipper / Flipper tray | `Modules/FlipperLogin` |
| 206 | 206  •  Flipper / Flipper tools | `Modules/FlipperLogin` |
| 207 | 207  •  Flipper / Authentication modes | `Modules/FlipperLogin` |
| 208 | 208  •  Flipper / Credential setup | `Modules/FlipperLogin` |
| 209 | 209  •  Flipper / Register device | `Modules/FlipperLogin` |
| 210 | 210  •  Flipper / Login test | `Modules/FlipperLogin` |
| 211 | 211  •  Flipper / Key label | `Modules/FlipperLogin` |
| 212 | 212  •  Emoji / Online icons | `Modules/EmojiFolderIcon` |
| 213 | 213  •  Emoji / Custom image | `Modules/EmojiFolderIcon` |
| 214 | 214  •  Emoji / Monogram | `Modules/EmojiFolderIcon` |
| 215 | 215  •  Emoji / Favorites | `Modules/EmojiFolderIcon` |
| 216 | 216  •  Emoji / Presets | `Modules/EmojiFolderIcon` |
| 217 | 217  •  Emoji / Auto-assign | `Modules/EmojiFolderIcon` |
| 218 | 218  •  Emoji / Custom folders | `Modules/EmojiFolderIcon` |
| 219 | 219  •  Emoji / System icons | `Modules/EmojiFolderIcon` |
| 220 | 220  •  Emoji / Tools | `Modules/EmojiFolderIcon` |
| 221 | 221  •  Emoji / Quick presets | `Modules/EmojiFolderIcon` |
| 222 | 222  •  Emoji / Online sources | `Modules/EmojiFolderIcon` |
| 223 | 223  •  Emoji / Skin tones | `Modules/EmojiFolderIcon` |
| 224 | 224  •  Emoji / Recent folders | `Modules/EmojiFolderIcon` |
| 225 | 225  •  Emoji / Save icon preset | `Modules/EmojiFolderIcon` |
| 226 | 226  •  Emoji / Hex color | `Modules/EmojiFolderIcon` |
| 227 | 227  •  Emoji / Folder targets | `Modules/EmojiFolderIcon` |
| 228 | 228  •  Emoji / Folder badge | `Modules/EmojiFolderIcon` |
| 229 | 229  •  Emoji / Icon cleanup | `Modules/EmojiFolderIcon` |
| 230 | 230  •  Emoji / Icon storage | `Modules/EmojiFolderIcon` |
| 231 | 231  •  Emoji / Image adjustments | `Modules/EmojiFolderIcon` |
| 232 | 232  •  Emoji / Batch results | `Modules/EmojiFolderIcon` |
| 233 | 233  •  Anivia / Anivia tray | `Modules/AniviaKM180Light` |
| 234 | 234  •  Shell / Bluetooth PIN | `Views/TopBarWindow.xaml.cs` |
| 235 | 235  •  Shell / Quick settings page 1 | `Views/TopBarWindow.xaml.cs` |
| 236 | 236  •  Shell / Quick settings page 2 | `Views/TopBarWindow.xaml.cs` |
| 237 | 237  •  Shell / Projection | `Views/TopBarWindow.xaml.cs` |
| 238 | 238  •  Shell / Theme shortcuts | `Views/TopBarWindow.xaml.cs` |
| 239 | 239  •  Shell / Saved snapshots | `Views/TopBarWindow.xaml.cs` |
| 240 | 240  •  Shell / Active windows | `Views/TopBarWindow.xaml.cs` |
| 241 | 241  •  Shell / Output devices | `Views/TopBarWindow.xaml.cs` |
| 242 | 242  •  Shell / Quick actions | `Views/StartMenuWindow.xaml.cs` |
| 243 | 243  •  Shell / Display language | `Views/TopBarWindow.xaml.cs` |
| 244 | 244  •  Desktop / New fence | `Views/DesktopIconsWindow.xaml.cs` |
| 245 | 245  •  Desktop / Rename fence | `Views/DesktopIconsWindow.xaml.cs` |
| 246 | 246  •  Desktop / Canvas presets | `Views/DesktopIconsWindow.xaml.cs` |
| 247 | 247  •  Desktop / Linux app picker | `Views/DesktopIconsWindow.xaml.cs` |
| 248 | 248  •  Desktop / Stack filter | `Views/DesktopIconsWindow.xaml.cs` |
| 249 | 249  •  Desktop / Sticky note editor | `Views/DesktopWidgetsWindow.xaml.cs` |
| 250 | 250  •  Terminal / Color schemes | `Views/DropdownTerminalWindow.xaml.cs` |
| 251 | 251  •  Terminal / Shell picker | `Views/DropdownTerminalWindow.xaml.cs` |
| 252 | 252  •  Terminal / Linux distributions | `Views/DropdownTerminalWindow.xaml.cs` |
| 253 | 253  •  Terminal / Pinned commands | `Views/DropdownTerminalWindow.xaml.cs` |
| 254 | 254  •  Settings / Search suggestions | `Views/SettingsWindow.xaml.cs` |
| 255 | 255  •  Settings / Wallpaper slideshow | `Views/SettingsWindow.xaml.cs` |
| 256 | 256  •  Files / Find in Preview | `Views/QuickLookWindow.xaml.cs` |
| 257 | 257  •  Files / Decrypt file | `Views/QuickLookWindow.xaml.cs` |
| 258 | 258  •  Files / QuickLook folder | `Views/QuickLookWindow.xaml.cs` |
| 259 | 259  •  Files / QuickLook media | `Views/QuickLookWindow.xaml.cs` |
| 260 | 260  •  Files / Archive preview | `Views/FileManagerWindow.xaml.cs` |
| 261 | 261  •  Files / Linux app discovery | `Views/FileManagerWindow.xaml.cs` |
| 262 | 262  •  Emoji / Image background | `Modules/EmojiFolderIcon` |
| 263 | 263  •  Emoji / Preview background | `Modules/EmojiFolderIcon` |
| 264 | 264  •  Emoji / Image mask | `Modules/EmojiFolderIcon` |
| 265 | 265  •  Flipper / Grace period | `Modules/FlipperLogin` |
| 266 | 266  •  Flipper / Bluetooth sensitivity | `Modules/FlipperLogin` |
| 267 | 267  •  Files / Grid view | `Views/FileManagerWindow.xaml.cs` |
| 268 | 268  •  Files / Preview pane | `Views/FileManagerWindow.xaml.cs` |
| 269 | 269  •  Files / Trash | `Views/FileManagerWindow.xaml.cs` |
| 270 | 270  •  Files / Search results | `Views/FileManagerWindow.xaml.cs` |
| 271 | 271  •  Terminal / Autocomplete | `Views/DropdownTerminalWindow.xaml.cs` |
| 272 | 272  •  Emoji / Image crop workspace | `Modules/EmojiFolderIcon` |
| 273 | 273  •  Overlays / Calendar and clocks | `Views/TopBarWindow.xaml.cs` |
| 274 | 274  •  Overlays / Window switcher | `Views/WindowSwitcherWindow.xaml.cs` |
| 275 | 275  •  Overlays / Dock thumbnails | `Views/DockWindow.xaml.cs` |
| 276 | 276  •  Overlays / Snap assist | `Views/SnapOverlayWindow.xaml.cs` |
| 277 | 277  •  Overlays / Color picker and ruler | `Views/ColorPickerOverlayWindow.xaml.cs` |
| 278 | 278  •  Overlays / Notification banner | `Views/ToastBannerWindow.cs` |
| 279 | 279  •  Overlays / Volume indicator | `Views/VolumeOsdWindow.cs` |
| 280 | 280  •  Overlays / Floating player | `Views/PipWindow.cs` |
| 281 | 281  •  Overlays / Pinned screenshot | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 282 | 282  •  Overlays / WSLg app frame | `Views/WslAppHostWindow.xaml.cs` |
| 283 | 283  •  Overlays / Web wallpaper | `Views/WebWallpaperWindow.xaml.cs` |
| 284 | 284  •  Overlays / Night light | `Views/NightLightOverlayWindow.cs` |
| 285 | 285  •  Overlays / Focus dimmer | `Views/FocusDimmerOverlayWindow.cs` |
| 286 | 286  •  Overlays / Secondary display | `Views/SecondaryBarWindow.cs + Views/SecondaryDockWindow.cs` |
| 287 | 287  •  Emoji / Explorer icon sizes | `Modules/EmojiFolderIcon` |
| 288 | 288  •  Shell / First-run style selection | `Views/FirstRunSetupWindow.cs` |
| 289 | 289 · Confirm pairing code | `Services/BluetoothWinRtService.cs · 152 · PairAsync` |
| 289 | 289 · Discard fence | `Views/DesktopIconsWindow.xaml.cs · 1437 · DiscardFence` |
| 289 | 289 · Review imported widget | `Views/DesktopWidgetsWindow.xaml.cs · 1395 · RenderCustomWidgets` |
| 289 | 289 · Startup recovery | `App.xaml.cs · 551 · OnStartupCore` |
| 290 | 290 · Delete permanently | `Views/FileManagerWindow.xaml.cs · 2461 · DeleteSelected` |
| 290 | 290 · Empty Recycle Bin | `Views/DockWindow.xaml.cs · 89 · DockWindow` |
| 290 | 290 · Empty Recycle Bin | `Views/FileManagerWindow.xaml.cs · 2400 · EmptyRecycleBin` |
| 290 | 290 · Secure shred | `Views/FileManagerWindow.xaml.cs · 5726 · SecureShredSelectedAsync` |
| 291 | 291 · Empty Recycle Bin | `Views/ResourceMonitorWindow.xaml.cs · 300 · BtnEmptyRecycle_Click` |
| 291 | 291 · Install watchdog | `Views/SettingsWindow.xaml.cs · 738 · EnsureDesktopWatchdogAsync` |
| 291 | 291 · Installation failed | `Views/SettingsWindow.xaml.cs · 751 · EnsureDesktopWatchdogAsync` |
| 291 | 291 · Watchdog unavailable | `Views/SettingsWindow.xaml.cs · 730 · EnsureDesktopWatchdogAsync` |
| 292 | 292 · Desktop mode is active | `Views/SettingsWindow.xaml.cs · 995 · ChkStartWithWindows_Changed` |
| 292 | 292 · Desktop mode unavailable | `Views/SettingsWindow.xaml.cs · 776 · EnsureDesktopWatchdogAsync` |
| 292 | 292 · Restore Windows shell | `Views/SettingsWindow.xaml.cs · 807 · BtnRestoreWindowsShell_Click` |
| 292 | 292 · Service start failed | `Views/SettingsWindow.xaml.cs · 758 · EnsureDesktopWatchdogAsync` |
| 293 | 293 · Remove startup service | `Views/SettingsWindow.xaml.cs · 1012 · ChkStartWithWindows_Changed` |
| 293 | 293 · Review scheduled command | `Views/SettingsWindow.xaml.cs · 1294 · RenderScheduledTasks` |
| 293 | 293 · Service error | `Views/SettingsWindow.xaml.cs · 1108 · RunServiceAction` |
| 293 | 293 · Startup unavailable | `Views/SettingsWindow.xaml.cs · 1044 · ChkStartWithWindows_Changed` |
| 294 | 294 · Diagnostics export failed | `Views/SettingsWindow.xaml.cs · 1481 · BtnExportDiagnostics_Click` |
| 294 | 294 · Diagnostics exported | `Views/SettingsWindow.xaml.cs · 1476 · BtnExportDiagnostics_Click` |
| 294 | 294 · Export diagnostics | `Views/SettingsWindow.xaml.cs · 1434 · BtnExportDiagnostics_Click` |
| 294 | 294 · Theme export failed | `Views/SettingsWindow.xaml.cs · 1589 · BtnExportTheme_Click` |
| 295 | 295 · Application still running | `Views/TopBarWindow.xaml.cs · 1778 · QuitTrayAppAsync` |
| 295 | 295 · Factory reset | `Views/SettingsWindow.xaml.cs · 2612 · BtnResetProfile_Click` |
| 295 | 295 · Force quit | `Views/TopBarWindow.xaml.cs · 1799 · ForceKillTrayApp` |
| 295 | 295 · Protected process | `Views/TopBarWindow.xaml.cs · 1786 · QuitTrayAppAsync` |
| 296 | 296 · Folder unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 24 · SelectStartupFolder` |
| 296 | 296 · Image load failed | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 72 · HandleDroppedPaths` |
| 296 | 296 · Report export failed | `Modules/HardwareInfo/MainWindow.cs · 1908 · OnExportClick` |
| 296 | 296 · Unregister distribution | `Views/WslControlWindow.xaml.cs · 816 · BtnUnregDistro_Click` |
| 297 | 297 · Multiple images dropped | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 75 · HandleDroppedPaths` |
| 297 | 297 · Preset save failed | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 105 · BtnQuickPreset_Click` |
| 297 | 297 · Preset unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 95 · BtnQuickPreset_Click` |
| 297 | 297 · Unsupported items | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 77 · HandleDroppedPaths` |
| 298 | 298 · Icons restored | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 307 · ChangeDesktopIcons` |
| 298 | 298 · Original icon restored | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 289 · ChangeDesktopIcons` |
| 298 | 298 · Restart Explorer | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 312 · ChangeDesktopIcons` |
| 298 | 298 · System icon updated | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 279 · ChangeDesktopIcons` |
| 299 | 299 · Duplicate presets | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 919 · ImportData` |
| 299 | 299 · Icon tool failed | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 528 · AddAction` |
| 299 | 299 · Remove preset | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 795 · ManagePresets` |
| 299 | 299 · Replace settings | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 950 · ImportData` |
| 300 | 300 · Apply matching icons | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1101 · AutoAssignByFolderName` |
| 300 | 300 · Icon exported | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1073 · ExportIconFile` |
| 300 | 300 · Monogram error | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1332 · CreateMonogramIcon` |
| 300 | 300 · Presets exported | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1183 · ExportAllPresets` |
| 301 | 301 · Delete icon file | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1436 · ReviewIconFiles` |
| 301 | 301 · Delete listed icons | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1447 · ReviewIconFiles` |
| 301 | 301 · Migration results | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1362 · MigrateFolderStorage` |
| 301 | 301 · Restore original icons | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1485 · ManageCustomizedFolders` |
| 302 | 302 · Explorer menu updated | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1567 · SetExplorerIntegration` |
| 302 | 302 · Folders restored | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1504 · ManageCustomizedFolders` |
| 302 | 302 · Integration unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.Tools.cs · 1545 · SetExplorerIntegration` |
| 302 | 302 · Startup error | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 191 · MainWindow` |
| 303 | 303 · Link unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 492 · OpenLink` |
| 303 | 303 · Online search failed | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 729 · SearchOnlineIconsAsync` |
| 303 | 303 · Page unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 813 · LoadOnlinePageAsync` |
| 303 | 303 · Preferences unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 198 · MainWindow` |
| 304 | 304 · Clipboard unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 939 · PasteImage_Executed` |
| 304 | 304 · Favorite update failed | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1114 · BtnFavorite_Click` |
| 304 | 304 · Icon unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1035 · EmojiGrid_SelectionChanged` |
| 304 | 304 · Image too large | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1102 · BtnFavorite_Click` |
| 305 | 305 · Image load failed | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1549 · BtnSelectImage_Click` |
| 305 | 305 · Invalid hex color | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1446 · PromptHexColor` |
| 305 | 305 · Preferences not saved | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1147 · SaveSettings` |
| 305 | 305 · Restore failed | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1275 · BtnManageFolders_Click` |
| 306 | 306 · Preview unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1614 · BackgroundSelector_SelectionChanged` |
| 306 | 306 · Preview unavailable | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1805 · RefreshEditedPreview` |
| 306 | 306 · Select a folder | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1878 · BtnApply_Click` |
| 306 | 306 · Select an icon | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 1884 · BtnApply_Click` |
| 307 | 307 · Batch results | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 2096 · ShowBatchResult` |
| 307 | 307 · Recovery command copied | `Modules/FlipperLogin/UI/Views/DiagnosticsDialog.xaml.cs · 91 · CopyRecovery_Click` |
| 307 | 307 · Select a folder | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 2058 · BtnRefresh_Click` |
| 307 | 307 · Select a folder | `Modules/EmojiFolderIcon/UI/MainWindow.xaml.cs · 2011 · RunFolderRestoreAsync` |
| 308 | 308 · Administrator required | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 725 · EnsureElevatedOrPrompt` |
| 308 | 308 · Administrator required | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 716 · EnsureElevatedOrPrompt` |
| 308 | 308 · Clipboard unavailable | `Modules/FlipperLogin/UI/Views/DiagnosticsDialog.xaml.cs · 100 · CopyRecovery_Click` |
| 308 | 308 · Log could not be cleared | `Modules/FlipperLogin/UI/Views/DiagnosticsDialog.xaml.cs · 121 · ClearLog_Click` |
| 309 | 309 · Remove registered key | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 852 · RemoveKeyBtn_Click` |
| 309 | 309 · Restore failed | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 819 · RestoreDefault_Click` |
| 309 | 309 · Restore Windows login | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 797 · RestoreDefault_Click` |
| 309 | 309 · Windows login restored | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 810 · RestoreDefault_Click` |
| 310 | 310 · Key removal failed | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 868 · RemoveKeyBtn_Click` |
| 310 | 310 · Login settings failed | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 961 · ApplyBtn_Click` |
| 310 | 310 · Login settings updated | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 952 · ApplyBtn_Click` |
| 310 | 310 · USB connection | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 982 · OpenU2fCliBtn_Click` |
| 311 | 311 · Backup exported | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1112 · ExportBackup_Click` |
| 311 | 311 · Backup failed | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1121 · ExportBackup_Click` |
| 311 | 311 · Rename failed | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1012 · RenameKeyBtn_Click` |
| 311 | 311 · USB connection failed | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 988 · OpenU2fCliBtn_Click` |
| 312 | 312 · Backup imported | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1140 · ImportBackup_Click` |
| 312 | 312 · Enable proximity | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1193 · BleBindBtn_Click` |
| 312 | 312 · Flipper version | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1212 · CheckUpdates_Click` |
| 312 | 312 · Import failed | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1149 · ImportBackup_Click` |
| 313 | 313 · Store updates | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1222 · CheckUpdates_Click` |
| 313 | 313 · Up to date | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1327 · CheckUpdates_Click` |
| 313 | 313 · Update available | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1275 · CheckUpdates_Click` |
| 313 | 313 · Update check failed | `Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs · 1337 · CheckUpdates_Click` |
| 314 | 314  •  Hardware Info / Adapter details | `Modules/HardwareInfo` |
| 315 | 315  •  Hardware Info / Testing latency | `Modules/HardwareInfo` |
| 316 | 316  •  Hardware Info / Private addresses | `Modules/HardwareInfo` |
| 317 | 317  •  Hardware Info / No adapters | `Modules/HardwareInfo` |
| 318 | 318  •  Hardware Info / Benchmark running | `Modules/HardwareInfo` |
| 319 | 319  •  Hardware Info / Benchmark results | `Modules/HardwareInfo` |
| 320 | 320  •  Resources / Live statistics and drives | `Views/ResourceMonitorWindow.xaml.cs` |
| 321 | 321  •  Files / Copying files | `Views/FileManagerWindow.xaml.cs` |
| 322 | 322  •  Files / Transfer paused | `Views/FileManagerWindow.xaml.cs` |
| 323 | 323  •  Files / Transfer complete | `Views/FileManagerWindow.xaml.cs` |
| 324 | 324  •  Files / Transfer failed | `Views/FileManagerWindow.xaml.cs` |
| 325 | 325  •  Files / File conflict | `Views/FileManagerWindow.xaml.cs` |
| 326 | 326  •  Files / Wi-Fi QR share | `Views/FileManagerWindow.xaml.cs` |
| 327 | 327  •  Terminal / Path suggestions | `Views/DropdownTerminalWindow.xaml.cs` |
| 328 | 328  •  Terminal / History suggestions | `Views/DropdownTerminalWindow.xaml.cs` |
| 329 | 329  •  Terminal / Command suggestions | `Views/DropdownTerminalWindow.xaml.cs` |
| 330 | 330  •  Terminal / AI generating | `Views/DropdownTerminalWindow.xaml.cs` |
| 331 | 331  •  Terminal / AI command review | `Views/DropdownTerminalWindow.xaml.cs` |
| 332 | 332  •  Terminal / AI unavailable | `Views/DropdownTerminalWindow.xaml.cs` |
| 333 | 333  •  Terminal / Session disconnected | `Views/DropdownTerminalWindow.xaml.cs` |
| 334 | 334  •  Terminal / Session restarting | `Views/DropdownTerminalWindow.xaml.cs` |
| 335 | 335  •  WSL / Installing Ubuntu | `Views/WslControlWindow.xaml.cs` |
| 336 | 336  •  WSL / Ubuntu installed | `Views/WslControlWindow.xaml.cs` |
| 337 | 337  •  WSL / Installation failed | `Views/WslControlWindow.xaml.cs` |
| 338 | 338  •  WSL / WSL service stopped | `Views/WslControlWindow.xaml.cs` |
| 339 | 339  •  WSL / WSL service unavailable | `Views/WslControlWindow.xaml.cs` |
| 340 | 340  •  WSL / WSL authentication failed | `Views/WslSudoPromptWindow.xaml.cs` |
| 341 | 341  •  Desktop / Privacy mode on | `Views/TopBarWindow.xaml.cs` |
| 342 | 342  •  Desktop / Privacy mode off | `Views/TopBarWindow.xaml.cs` |
| 343 | 343  •  Drag and drop / Drop files on shelf | `Views/TopBarWindow.xaml.cs` |
| 344 | 344  •  Drag and drop / Pin to dock | `Views/DockWindow.xaml.cs` |
| 345 | 345  •  Drag and drop / Move to fence | `Views/DesktopIconsWindow.xaml.cs` |
| 346 | 346  •  Desktop / Dual-monitor layout | `Views/SecondaryBarWindow.cs` |
| 347 | 347  •  Hardware Info / Reading hardware inventory | `Modules/HardwareInfo` |
| 348 | 348  •  Hardware Info / No adapters detected | `Modules/HardwareInfo` |
| 349 | 349  •  Hardware Info / Running memory test | `Modules/HardwareInfo` |
| 350 | 350  •  Hardware Info / Report exported | `Modules/HardwareInfo` |
| 351 | 351  •  Hardware Info / Could not export report | `Modules/HardwareInfo` |
| 352 | 352  •  Emoji Folder Icon / Searching online icons | `Modules/EmojiFolderIcon` |
| 353 | 353  •  Emoji Folder Icon / Online library unavailable | `Modules/EmojiFolderIcon` |
| 354 | 354  •  Emoji Folder Icon / Applying icons to folders | `Modules/EmojiFolderIcon` |
| 355 | 355  •  Emoji Folder Icon / Folder icons updated | `Modules/EmojiFolderIcon` |
| 356 | 356  •  Emoji Folder Icon / Could not update folder icons | `Modules/EmojiFolderIcon` |
| 357 | 357  •  Anivia KM180 / Checking keyboards | `Modules/AniviaKM180Light` |
| 358 | 358  •  Anivia KM180 / Keyboard disconnected | `Modules/AniviaKM180Light` |
| 359 | 359  •  Anivia KM180 / Refreshing connected keyboards | `Modules/AniviaKM180Light` |
| 360 | 360  •  Anivia KM180 / Backlight is on | `Modules/AniviaKM180Light` |
| 361 | 361  •  Anivia KM180 / Backlight unavailable | `Modules/AniviaKM180Light` |
| 362 | 362  •  Flipper Login / Looking for Flipper Zero | `Modules/FlipperLogin` |
| 363 | 363  •  Flipper Login / USB disconnected | `Modules/FlipperLogin` |
| 364 | 364  •  Flipper Login / Waiting for device confirmation | `Modules/FlipperLogin` |
| 365 | 365  •  Flipper Login / Login test passed | `Modules/FlipperLogin` |
| 366 | 366  •  Flipper Login / Login test failed | `Modules/FlipperLogin` |
| 367 | 367  •  Appearance / Light | `Views/FileManagerWindow.xaml.cs` |
| 368 | 368  •  Appearance / Compact | `Views/FileManagerWindow.xaml.cs` |
| 369 | 369  •  Appearance / Classic Retro light | `Views/FileManagerWindow.xaml.cs` |
| 370 | 370  •  Appearance / Classic Retro dark | `Views/FileManagerWindow.xaml.cs` |
| 371 | 371  •  Appearance / Transparency | `Views/FileManagerWindow.xaml.cs` |
| 372 | 372  •  Control states / Dark controls | `Views/SettingsWindow.xaml.cs` |
| 373 | 373  •  Control states / Light controls | `Views/SettingsWindow.xaml.cs` |
| 374 | 374  •  Smart DE Files / Empty folder | `Interaction and scaling concepts` |
| 375 | 375  •  Smart DE Files / Inline rename | `Interaction and scaling concepts` |
| 376 | 376  •  Empty and editing states / Start / No matching apps | `Interaction and scaling concepts` |
| 377 | 377  •  Settings / No matching settings | `Interaction and scaling concepts` |
| 378 | 378  •  Empty and editing states / Wi-Fi / Searching | `Interaction and scaling concepts` |
| 379 | 379  •  Empty and editing states / Wi-Fi / No results | `Interaction and scaling concepts` |
| 380 | 380  •  Empty and editing states / Bluetooth / Searching | `Interaction and scaling concepts` |
| 381 | 381  •  Empty and editing states / Bluetooth / No results | `Interaction and scaling concepts` |
| 382 | 382  •  Hardware Info / No matching specifications | `Interaction and scaling concepts` |
| 383 | 383  •  Emoji Folder Icon / No icons found | `Interaction and scaling concepts` |
| 384 | 384  •  Empty and editing states / Emoji Folder Icon / No automatic match | `Interaction and scaling concepts` |
| 385 | 385  •  Interaction details / Toolbar tooltip | `Interaction and scaling concepts` |
| 386 | 386  •  Interaction details / Open dropdown | `Interaction and scaling concepts` |
| 387 | 387  •  Interaction details / Scrollbar and keyboard navigation | `Interaction and scaling concepts` |
| 388 | 388  •  Display scaling / 1366 × 768   /   100% | `Interaction and scaling concepts` |
| 389 | 389  •  Display scaling / 1600 × 900   /   125% | `Interaction and scaling concepts` |
| 390 | 390  •  Display scaling / 1920 × 1080   /   150% | `Interaction and scaling concepts` |
| 391 | 391  •  Display scaling / 1920 × 1080   /   200% | `Interaction and scaling concepts` |
| 392 | 392  •  Calendar / Daily reminders | `Views/TopBarWindow.xaml.cs` |
| 393 | 393  •  Calendar / Add reminder | `Views/TopBarWindow.xaml.cs` |
| 394 | 394  •  Calendar / Completed reminder | `Views/TopBarWindow.xaml.cs` |
| 395 | 395  •  Calendar / After deletion | `Views/TopBarWindow.xaml.cs` |
| 396 | 396  •  Calendar / No reminders | `Views/TopBarWindow.xaml.cs` |
| 397 | 397  •  WSL / Default user and cron jobs | `Views/WslControlWindow.xaml.cs` |
| 398 | 398  •  WSL / Empty crontab | `Views/WslControlWindow.xaml.cs` |
| 399 | 399  •  WSL / User updated | `Views/WslControlWindow.xaml.cs` |
| 400 | 400  •  WSL / User update failed | `Views/WslControlWindow.xaml.cs` |
| 401 | 401  •  WSL / No WSL distributions installed | `Views/WslControlWindow.xaml.cs` |
| 402 | 402  •  WSL / No Docker or Podman containers | `Views/WslControlWindow.xaml.cs` |
| 403 | 403  •  WSL / No listening TCP ports | `Views/WslControlWindow.xaml.cs` |
| 404 | 404  •  WSL / No active Linux processes | `Views/WslControlWindow.xaml.cs` |
| 405 | 405  •  WSL / No usbipd devices found | `Views/WslControlWindow.xaml.cs` |
| 406 | 406  •  Shell availability / Empty window stack | `Views/TopBarWindow.xaml.cs` |
| 407 | 407  •  Shell availability / Weather offline | `Views/TopBarWindow.xaml.cs` |
| 408 | 408  •  Shell availability / Empty tray | `Views/TopBarWindow.xaml.cs` |
| 409 | 409  •  Shell availability / No removable drives | `Views/TopBarWindow.xaml.cs` |
| 410 | 410  •  Shell availability / No USB devices | `Views/TopBarWindow.xaml.cs` |
| 411 | 411  •  Shell availability / Bluetooth unavailable | `Views/TopBarWindow.xaml.cs` |
| 412 | 412  •  Shell availability / Wi-Fi unavailable | `Views/TopBarWindow.xaml.cs` |
| 413 | 413  •  Shell availability / Waiting for Wi-Fi | `Views/TopBarWindow.xaml.cs` |
| 414 | 414  •  Shell availability / No audio sessions | `Views/TopBarWindow.xaml.cs` |
| 415 | 415  •  Resources / No ready drives | `Views/ResourceMonitorWindow.xaml.cs` |
| 416 | 416  •  Resources / No large files | `Views/ResourceMonitorWindow.xaml.cs` |
| 417 | 417  •  Feedback and results / Batch Rename · Name collisions | `Views/BatchRenameWindow.cs` |
| 418 | 418  •  Feedback and results / Clipboard · Empty | `Views/TopBarWindow.xaml.cs` |
| 419 | 419  •  Feedback and results / Drop shelf · Empty | `Views/TopBarWindow.xaml.cs` |
| 420 | 420  •  Feedback and results / Notifications · All empty | `Views/TopBarWindow.xaml.cs` |
| 421 | 421  •  Feedback and results / Notifications · System empty | `Views/TopBarWindow.xaml.cs` |
| 422 | 422  •  Feedback and results / Notifications · Errors empty | `Views/TopBarWindow.xaml.cs` |
| 423 | 423  •  Feedback and results / Notifications · System results | `Views/TopBarWindow.xaml.cs` |
| 424 | 424  •  Feedback and results / Notifications · Errors results | `Views/TopBarWindow.xaml.cs` |
| 425 | 425  •  Feedback and results / Notifications · All results | `Views/TopBarWindow.xaml.cs` |
| 426 | 426  •  Feedback and results / Duplicate Finder · No duplicates | `Views/FileManagerWindow.xaml.cs` |
| 427 | 427  •  Feedback and results / Compare folders · Nothing to sync | `Views/FileManagerWindow.xaml.cs` |
| 428 | 428  •  File and clipboard feedback / Batch Rename · Success | `Views/BatchRenameWindow.cs` |
| 429 | 429  •  File and clipboard feedback / Batch Rename · Undo complete | `Views/BatchRenameWindow.cs` |
| 430 | 430  •  File and clipboard feedback / Checksum · Match | `Views/FileManagerWindow.xaml.cs` |
| 431 | 431  •  File and clipboard feedback / Checksum · Mismatch | `Views/FileManagerWindow.xaml.cs` |
| 432 | 432  •  File and clipboard feedback / Checksum · Computing | `Views/FileManagerWindow.xaml.cs` |
| 433 | 433  •  File and clipboard feedback / Checksum · Read error | `Views/FileManagerWindow.xaml.cs` |
| 434 | 434  •  File and clipboard feedback / Duplicate Finder · Scan failed | `Views/FileManagerWindow.xaml.cs` |
| 435 | 435  •  File and clipboard feedback / Compare folders · Invalid paths | `Views/FileManagerWindow.xaml.cs` |
| 436 | 436  •  File and clipboard feedback / Clipboard · Unpinned | `Views/TopBarWindow.xaml.cs` |
| 437 | 437  •  File and clipboard feedback / Clipboard · Pinned | `Views/TopBarWindow.xaml.cs` |
| 438 | 438  •  Capture and clipboard / Region actions | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 439 | 439  •  Capture and clipboard / Recording in progress | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 440 | 440  •  Capture and clipboard / Recording saved | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 441 | 441  •  Capture and clipboard / FFmpeg unavailable | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 442 | 442  •  Capture and clipboard / Screenshot OCR · Text copied | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 443 | 443  •  Capture and clipboard / Screenshot OCR · No text | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 444 | 444  •  Capture and clipboard / Screenshot OCR · Failed | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 445 | 445  •  Capture and clipboard / Clipboard · Share and extract | `Views/TopBarWindow.xaml.cs` |
| 446 | 446  •  Capture and clipboard / Clipboard · Expanded QR code | `Views/TopBarWindow.xaml.cs` |
| 447 | 447  •  Capture and clipboard / Clipboard OCR · Copied | `Views/TopBarWindow.xaml.cs` |
| 448 | 448  •  Capture and clipboard / Clipboard OCR · No text | `Views/TopBarWindow.xaml.cs` |
| 449 | 449  •  Capture and clipboard / Clipboard OCR · Failed | `Views/TopBarWindow.xaml.cs` |
| 450 | 450  •  Capture and clipboard / History exported | `Views/TopBarWindow.xaml.cs` |
| 451 | 451  •  Connectivity and devices / Wi-Fi · Connecting… | `Views/TopBarWindow.xaml.cs` |
| 452 | 452  •  Connectivity and devices / Wi-Fi · Connected to Studio | `Views/TopBarWindow.xaml.cs` |
| 453 | 453  •  Connectivity and devices / Wi-Fi · Could not connect to Studio | `Views/TopBarWindow.xaml.cs` |
| 454 | 454  •  Connectivity and devices / Wi-Fi · Radio change failed | `Views/TopBarWindow.xaml.cs` |
| 455 | 455  •  Connectivity and devices / Bluetooth · Paired | `Views/TopBarWindow.xaml.cs` |
| 456 | 456  •  Connectivity and devices / Bluetooth · Connected | `Views/TopBarWindow.xaml.cs` |
| 457 | 457  •  Connectivity and devices / Bluetooth · Disconnected | `Views/TopBarWindow.xaml.cs` |
| 458 | 458  •  Connectivity and devices / Bluetooth · Unpaired | `Views/TopBarWindow.xaml.cs` |
| 459 | 459  •  Connectivity and devices / USB hardware · Hardware removed | `Views/TopBarWindow.xaml.cs` |
| 460 | 460  •  Connectivity and devices / USB hardware · Cannot remove device | `Views/TopBarWindow.xaml.cs` |
| 461 | 461  •  Connectivity and devices / USB hardware · Eject failed | `Views/TopBarWindow.xaml.cs` |
| 462 | 462  •  Connectivity and devices / Checking IP and latency | `Views/TopBarWindow.xaml.cs` |
| 463 | 463  •  Connectivity and devices / Public IP and latency | `Views/TopBarWindow.xaml.cs` |
| 464 | 464  •  Connectivity and devices / Ping timeout | `Views/TopBarWindow.xaml.cs` |
| 465 | 465  •  WSL / Users & cron jobs · No distribution | `Views/WslControlWindow.xaml.cs` |
| 466 | 466  •  WSL / Processes · No distribution | `Views/WslControlWindow.xaml.cs` |
| 467 | 467  •  WSL / Containers · No distribution | `Views/WslControlWindow.xaml.cs` |
| 468 | 468  •  WSL / Listening ports · No distribution | `Views/WslControlWindow.xaml.cs` |
| 469 | 469  •  WSL / Systemd services · No distribution | `Views/WslControlWindow.xaml.cs` |
| 470 | 470  •  WSL / USB devices · No distribution | `Views/WslControlWindow.xaml.cs` |
| 471 | 471  •  WSL / Users & cron jobs · Empty | `Views/WslControlWindow.xaml.cs` |
| 472 | 472  •  WSL / Processes · Empty | `Views/WslControlWindow.xaml.cs` |
| 473 | 473  •  WSL / Containers · Empty | `Views/WslControlWindow.xaml.cs` |
| 474 | 474  •  WSL / Listening ports · Empty | `Views/WslControlWindow.xaml.cs` |
| 475 | 475  •  WSL / Systemd services · Empty | `Views/WslControlWindow.xaml.cs` |
| 476 | 476  •  WSL / USB devices · Empty | `Views/WslControlWindow.xaml.cs` |
| 477 | 477  •  WSL / Default user unavailable | `Views/WslControlWindow.xaml.cs` |
| 478 | 478  •  WSL availability / EmptyStateCard · Component reference | `Views/EmptyStateCard.cs` |
| 479 | 479  •  Focus cycle / Focus paused | `Services/FocusTimerService.cs` |
| 480 | 480  •  Focus cycle / Focus running | `Services/FocusTimerService.cs` |
| 481 | 481  •  Focus cycle / Session complete | `Services/FocusTimerService.cs` |
| 482 | 482  •  Focus cycle / Break running | `Services/FocusTimerService.cs` |
| 483 | 483  •  Focus cycle / Break paused | `Services/FocusTimerService.cs` |
| 484 | 484  •  Focus cycle / Break finished | `Services/FocusTimerService.cs` |
| 485 | 485  •  Focus cycle / Reset | `Services/FocusTimerService.cs` |
| 486 | 486  •  WSL / Exporting Snapshot | `Views/WslControlWindow.xaml.cs` |
| 487 | 487  •  WSL / Snapshot Exported | `Views/WslControlWindow.xaml.cs` |
| 488 | 488  •  WSL / Export Failed | `Views/WslControlWindow.xaml.cs` |
| 489 | 489  •  WSL / Cloning Distro | `Views/WslControlWindow.xaml.cs` |
| 490 | 490  •  WSL / Distro Cloned | `Views/WslControlWindow.xaml.cs` |
| 491 | 491  •  WSL / Clone Failed | `Views/WslControlWindow.xaml.cs` |
| 492 | 492  •  WSL / Moving Distro | `Views/WslControlWindow.xaml.cs` |
| 493 | 493  •  WSL / Distro Moved | `Views/WslControlWindow.xaml.cs` |
| 494 | 494  •  WSL / Move Failed | `Views/WslControlWindow.xaml.cs` |
| 495 | 495  •  WSL / Compacting VHDX | `Views/WslControlWindow.xaml.cs` |
| 496 | 496  •  WSL / Disk Compacted | `Views/WslControlWindow.xaml.cs` |
| 497 | 497  •  WSL / Compact Failed | `Views/WslControlWindow.xaml.cs` |
| 498 | 498  •  WSL / Compact Info | `Views/WslControlWindow.xaml.cs` |
| 499 | 499  •  WSL / Git Bridged | `Views/WslControlWindow.xaml.cs` |
| 500 | 500  •  WSL / Bridge Failed | `Views/WslControlWindow.xaml.cs` |
| 501 | 501  •  WSL / Installing htop | `Views/WslControlWindow.xaml.cs` |
| 502 | 502  •  WSL / Package Installed | `Views/WslControlWindow.xaml.cs` |
| 503 | 503  •  WSL / Install Failed | `Views/WslControlWindow.xaml.cs` |
| 504 | 504  •  WSL / Updating Packages | `Views/WslControlWindow.xaml.cs` |
| 505 | 505  •  WSL / Update Complete | `Views/WslControlWindow.xaml.cs` |
| 506 | 506  •  WSL / Update Failed | `Views/WslControlWindow.xaml.cs` |
| 507 | 507  •  WSL / Cleaning package cache | `Views/WslControlWindow.xaml.cs` |
| 508 | 508  •  WSL / Cleanup Complete | `Views/WslControlWindow.xaml.cs` |
| 509 | 509  •  WSL / Cleanup Failed | `Views/WslControlWindow.xaml.cs` |
| 510 | 510  •  WSL / Synced Env Vars | `Views/WslControlWindow.xaml.cs` |
| 511 | 511  •  WSL / Sync Failed | `Views/WslControlWindow.xaml.cs` |
| 512 | 512  •  WSL / Starting WSL service | `Views/WslControlWindow.xaml.cs` |
| 513 | 513  •  WSL / Service Toggle Failed | `Views/WslControlWindow.xaml.cs` |
| 514 | 514  •  WSL / Kill Process Failed | `Views/WslControlWindow.xaml.cs` |
| 515 | 515  •  WSL / Action Failed | `Views/WslControlWindow.xaml.cs` |
| 516 | 516 · Saved .wslconfig | `Views/WslControlWindow.xaml.cs` |
| 517 | 517 · Save Incomplete | `Views/WslControlWindow.xaml.cs` |
| 518 | 518 · Save Failed | `Views/WslControlWindow.xaml.cs` |
| 519 | 519 · Distro Removed | `Views/WslControlWindow.xaml.cs` |
| 520 | 520 · Unregister Failed | `Views/WslControlWindow.xaml.cs` |
| 521 | 521 · Stop Distro Failed | `Views/WslControlWindow.xaml.cs` |
| 522 | 522 · usbipd Error · Attach | `Views/WslControlWindow.xaml.cs` |
| 523 | 523 · usbipd Error · Detach | `Views/WslControlWindow.xaml.cs` |
| 524 | 524 · WSLg Restarted / Shut Down | `Views/WslControlWindow.xaml.cs` |
| 525 | 525 · U2F ready tray | `Modules/FlipperLogin/UI/Tray/TrayIconManager.cs` |
| 526 | 526 · Open U2F app tray | `Modules/FlipperLogin/UI/Tray/TrayIconManager.cs` |
| 527 | 527 · Disconnected tray | `Modules/FlipperLogin/UI/Tray/TrayIconManager.cs` |
| 528 | 528 · U2F ready notification | `Modules/FlipperLogin/UI/Tray/TrayIconManager.cs` |
| 529 | 529 · USB connected notification | `Modules/FlipperLogin/UI/Tray/TrayIconManager.cs` |
| 530 | 530 · Unplugged lock warning | `Modules/FlipperLogin/UI/Tray/TrayIconManager.cs` |
| 531 | 531  •  Terminal feedback / Output Copied | `Views/DropdownTerminalWindow.xaml.cs` |
| 532 | 532  •  Terminal feedback / Log Saved | `Views/DropdownTerminalWindow.xaml.cs` |
| 533 | 533  •  Resource Monitor / Temp Files Cleaned | `Views/ResourceMonitorWindow.xaml.cs` |
| 534 | 534  •  Resource Monitor / Emptied | `Views/ResourceMonitorWindow.xaml.cs` |
| 535 | 535  •  Resource Monitor / Could Not Empty | `Views/ResourceMonitorWindow.xaml.cs` |
| 536 | 536  •  Resource Monitor / Empty Recycle Bin failed | `Views/ResourceMonitorWindow.xaml.cs` |
| 537 | 537  •  Resource Monitor / Endpoint Copied | `Views/ResourceMonitorWindow.xaml.cs` |
| 538 | 538  •  Resource Monitor / Command Copied | `Views/ResourceMonitorWindow.xaml.cs` |
| 539 | 539  •  Resource Monitor / Cannot Inspect Process | `Views/ResourceMonitorWindow.xaml.cs` |
| 540 | 540  •  Resource Monitor / Cannot End Process | `Views/ResourceMonitorWindow.xaml.cs` |
| 541 | 541  •  Resource Monitor / Top Processes Copied | `Views/ResourceMonitorWindow.xaml.cs` |
| 542 | 542  •  Resource Monitor / System Specs Copied | `Views/ResourceMonitorWindow.xaml.cs` |
| 543 | 543  •  Dock feedback / Emptied | `Views/DockWindow.xaml.cs` |
| 544 | 544  •  Dock feedback / Could Not Empty | `Views/DockWindow.xaml.cs` |
| 545 | 545  •  Dock feedback / Error | `Views/DockWindow.xaml.cs` |
| 546 | 546  •  Dock feedback / Couldn’t open Music | `Views/DockWindow.xaml.cs` |
| 547 | 547  •  Anivia KM180 / Backlight off · Guard paused | `Modules/AniviaKM180Light/MainWindow.xaml.cs` |
| 548 | 548  •  Anivia KM180 / Backlight on · Guard paused | `Modules/AniviaKM180Light/MainWindow.xaml.cs` |
| 549 | 549  •  Anivia KM180 / Backlight off · Guard enabled | `Modules/AniviaKM180Light/MainWindow.xaml.cs` |
| 550 | 550  •  Anivia KM180 / Backlight on · Guard enabled | `Modules/AniviaKM180Light/MainWindow.xaml.cs` |
| 551 | 551  •  First run / Startup · Approve the UAC prompt | `Views/FirstRunSetupWindow.cs` |
| 552 | 552  •  First run / Startup · Start with Windows is ON | `Views/FirstRunSetupWindow.cs` |
| 553 | 553  •  First run / Startup · Service install failed | `Views/FirstRunSetupWindow.cs` |
| 554 | 554  •  First run / Startup · Start with Windows not set up · cancelled | `Views/FirstRunSetupWindow.cs` |
| 555 | 555  •  First run / Startup · Start with Windows not set up · interrupted | `Views/FirstRunSetupWindow.cs` |
| 556 | 556  •  First run / Startup · Set up startup later | `Views/FirstRunSetupWindow.cs` |
| 557 | 557  •  Settings results / Recovery tools · Settings Exported | `Views/SettingsWindow.xaml.cs` |
| 558 | 558  •  Settings results / Recovery tools · Settings Imported | `Views/SettingsWindow.xaml.cs` |
| 559 | 559  •  Settings results / Recovery tools · Settings Imported · review | `Views/SettingsWindow.xaml.cs` |
| 560 | 560  •  Settings results / Recovery tools · Settings Reset | `Views/SettingsWindow.xaml.cs` |
| 561 | 561  •  Settings results / Recovery tools · Summary Copied | `Views/SettingsWindow.xaml.cs` |
| 562 | 562  •  Settings results / Graphics · GPU Settings Applied | `Views/SettingsWindow.xaml.cs` |
| 563 | 563  •  Settings results / Graphics · GPU Adapter Preference Saved | `Views/SettingsWindow.xaml.cs` |
| 564 | 564  •  Settings results / Hotkeys · Global Hotkeys Updated | `Views/SettingsWindow.xaml.cs` |
| 565 | 565  •  Settings results / Hotkeys · Defaults Restored | `Views/SettingsWindow.xaml.cs` |
| 566 | 566  •  Settings results / Wallpaper · Windows Background Sync ON | `Views/SettingsWindow.xaml.cs` |
| 567 | 567  •  Settings results / Wallpaper · Windows Background Sync OFF | `Views/SettingsWindow.xaml.cs` |
| 568 | 568  •  Settings results / Wallpaper · Reloaded | `Views/SettingsWindow.xaml.cs` |
| 569 | 569  •  Settings results / Wallpaper · Default wallpaper unavailable | `Views/SettingsWindow.xaml.cs` |
| 570 | 570  •  Settings results / Wallpaper · Smart DE wallpaper restored | `Views/SettingsWindow.xaml.cs` |
| 571 | 571  •  Settings results / WSL connector · Connector Installed | `Views/SettingsWindow.xaml.cs` |
| 572 | 572  •  Settings results / WSL connector · Install Failed | `Views/SettingsWindow.xaml.cs` |
| 573 | 573  •  Settings results / WSL connector · Theme Synced | `Views/SettingsWindow.xaml.cs` |
| 574 | 574  •  Settings results / WSL connector · Theme Sync Failed | `Views/SettingsWindow.xaml.cs` |
| 575 | 575  •  Settings results / WSL connector · Default DE Forced | `Views/SettingsWindow.xaml.cs` |
| 576 | 576  •  Settings results / WSL connector · Force Default Failed | `Views/SettingsWindow.xaml.cs` |
| 577 | 577  •  QuickLook results / QuickLook · Path Copied | `Views/QuickLookWindow.xaml.cs` |
| 578 | 578  •  QuickLook results / QuickLook · Image Copied | `Views/QuickLookWindow.xaml.cs` |
| 579 | 579  •  QuickLook results / QuickLook · SHA-256 copied | `Views/QuickLookWindow.xaml.cs` |
| 580 | 580  •  QuickLook results / QuickLook · Select a File | `Views/QuickLookWindow.xaml.cs` |
| 581 | 581  •  QuickLook results / QuickLook · Share Failed | `Views/QuickLookWindow.xaml.cs` |
| 582 | 582  •  Picker and ruler / Color Picker · HEX Color Copied | `Views/ColorPickerOverlayWindow.xaml.cs` |
| 583 | 583  •  Picker and ruler / Color Picker · RGB Copied | `Views/ColorPickerOverlayWindow.xaml.cs` |
| 584 | 584  •  Picker and ruler / Color Picker · RGB Color Copied | `Views/ColorPickerOverlayWindow.xaml.cs` |
| 585 | 585  •  Picker and ruler / Color Picker · CSS Variable Copied | `Views/ColorPickerOverlayWindow.xaml.cs` |
| 586 | 586  •  Picker and ruler / Color Picker · Smart DE Accent Updated | `Views/ColorPickerOverlayWindow.xaml.cs` |
| 587 | 587  •  Picker and ruler / Pixel Ruler · Measurement Copied | `Views/ColorPickerOverlayWindow.xaml.cs` |
| 588 | 588  •  Startup and recovery / Not installed | `Views/SettingsWindow.xaml.cs` |
| 589 | 589  •  Startup and recovery / Installed — Stopped | `Views/SettingsWindow.xaml.cs` |
| 590 | 590  •  Startup and recovery / Starting… | `Views/SettingsWindow.xaml.cs` |
| 591 | 591  •  Startup and recovery / Stopping… | `Views/SettingsWindow.xaml.cs` |
| 592 | 592  •  Startup and recovery / Installed — Running | `Views/SettingsWindow.xaml.cs` |
| 593 | 593  •  Startup and recovery / Installed — Paused | `Views/SettingsWindow.xaml.cs` |
| 594 | 594  •  Startup and recovery / Unknown | `Views/SettingsWindow.xaml.cs` |
| 595 | 595  •  Startup and recovery / Legacy startup only | `Views/SettingsWindow.xaml.cs` |
| 596 | 596  •  Scheduled tasks / Paused import | `Views/SettingsWindow.xaml.cs` |
| 597 | 597  •  Scheduled tasks / Review imported command | `Views/SettingsWindow.xaml.cs` |
| 598 | 598  •  Scheduled tasks / Command enabled | `Views/SettingsWindow.xaml.cs` |
| 599 | 599  •  Scheduled tasks / Task limit reached | `Views/SettingsWindow.xaml.cs` |
| 600 | 600  •  Desktop preferences / Windows Explorer Replaced | `Views/SettingsWindow.xaml.cs` |
| 601 | 601  •  Desktop preferences / Windows Explorer Restored | `Views/SettingsWindow.xaml.cs` |
| 602 | 602  •  Desktop preferences / Positions Reset | `Views/SettingsWindow.xaml.cs` |
| 603 | 603  •  QuickLook file protection / Set passphrase | `Views/QuickLookWindow.xaml.cs` |
| 604 | 604  •  QuickLook file protection / Encrypting | `Views/QuickLookWindow.xaml.cs` |
| 605 | 605  •  QuickLook file protection / Encrypted | `Views/QuickLookWindow.xaml.cs` |
| 606 | 606  •  QuickLook file protection / Enter passphrase | `Views/QuickLookWindow.xaml.cs` |
| 607 | 607  •  QuickLook file protection / Decrypting | `Views/QuickLookWindow.xaml.cs` |
| 608 | 608  •  QuickLook file protection / Decrypted | `Views/QuickLookWindow.xaml.cs` |
| 609 | 609  •  QuickLook file protection / Wrong passphrase or unreadable file | `Views/QuickLookWindow.xaml.cs` |
| 610 | 610  •  File Manager results / Invalid Folder Name | `Views/FileManagerWindow.xaml.cs` |
| 611 | 611  •  File Manager results / New Folder Failed | `Views/FileManagerWindow.xaml.cs` |
| 612 | 612  •  File Manager results / Invalid File Name | `Views/FileManagerWindow.xaml.cs` |
| 613 | 613  •  File Manager results / New File Failed | `Views/FileManagerWindow.xaml.cs` |
| 614 | 614  •  File Manager results / Clipboard Error | `Views/FileManagerWindow.xaml.cs` |
| 615 | 615  •  File Manager results / Saved Image | `Views/FileManagerWindow.xaml.cs` |
| 616 | 616  •  File Manager results / Saved Text | `Views/FileManagerWindow.xaml.cs` |
| 617 | 617  •  File Manager results / Paste Failed | `Views/FileManagerWindow.xaml.cs` |
| 618 | 618  •  File Manager results / Transfer Skipped | `Views/FileManagerWindow.xaml.cs` |
| 619 | 619  •  File Manager results / Transfer Error | `Views/FileManagerWindow.xaml.cs` |
| 620 | 620  •  File Manager results / Transfer Failed | `Views/FileManagerWindow.xaml.cs` |
| 621 | 621  •  File Manager results / Duplicate Failed | `Views/FileManagerWindow.xaml.cs` |
| 622 | 622  •  File Manager results / Undo Failed | `Views/FileManagerWindow.xaml.cs` |
| 623 | 623  •  File Manager results / Create Shortcut Failed | `Views/FileManagerWindow.xaml.cs` |
| 624 | 624  •  File Manager results / Created ZIP | `Views/FileManagerWindow.xaml.cs` |
| 625 | 625  •  File Manager results / ZIP Failed | `Views/FileManagerWindow.xaml.cs` |
| 626 | 626  •  File Manager results / Extracted ZIP | `Views/FileManagerWindow.xaml.cs` |
| 627 | 627  •  File Manager results / Extract Failed | `Views/FileManagerWindow.xaml.cs` |
| 628 | 628  •  Desktop actions / Fences are locked | `Views/DesktopIconsWindow.xaml.cs` |
| 629 | 629  •  Desktop actions / Folder Linked | `Views/DesktopIconsWindow.xaml.cs` |
| 630 | 630  •  Desktop actions / Link Failed | `Views/DesktopIconsWindow.xaml.cs` |
| 631 | 631  •  Desktop actions / Pinned | `Views/DesktopIconsWindow.xaml.cs` |
| 632 | 632  •  Desktop actions / Unpinned | `Views/DesktopIconsWindow.xaml.cs` |
| 633 | 633  •  Desktop actions / Launch Failed | `Views/DesktopIconsWindow.xaml.cs` |
| 634 | 634  •  File tools / Duplicate Finder · Partial scan | `Views/FileManagerWindow.xaml.cs` |
| 635 | 635  •  File tools / Duplicate Finder · Partial scan · no matches | `Views/FileManagerWindow.xaml.cs` |
| 636 | 636  •  File tools / Duplicate Finder · Cleaned | `Views/FileManagerWindow.xaml.cs` |
| 637 | 637  •  File tools / File Diff · File Too Large | `Views/FileManagerWindow.xaml.cs` |
| 638 | 638  •  File tools / File Diff · Failed | `Views/FileManagerWindow.xaml.cs` |
| 639 | 639  •  File tools / Split File · Chunk Too Small | `Views/FileManagerWindow.xaml.cs` |
| 640 | 640  •  File tools / Split File · Complete | `Views/FileManagerWindow.xaml.cs` |
| 641 | 641  •  File tools / Split File · Split File Failed | `Views/FileManagerWindow.xaml.cs` |
| 642 | 642  •  File tools / Merge Parts · Complete | `Views/FileManagerWindow.xaml.cs` |
| 643 | 643  •  File tools / Merge Parts · Merge Parts Failed | `Views/FileManagerWindow.xaml.cs` |
| 644 | 644  •  File tools / Set Modified Date · Invalid Date | `Views/FileManagerWindow.xaml.cs` |
| 645 | 645  •  File tools / Set Modified Date · Timestamps Updated | `Views/FileManagerWindow.xaml.cs` |
| 646 | 646  •  File tools / Archive Browser · Cannot Read ZIP | `Views/FileManagerWindow.xaml.cs` |
| 647 | 647  •  File tools / Archive Browser · Open Failed | `Views/FileManagerWindow.xaml.cs` |
| 648 | 648  •  File tools / Archive Browser · Extracted | `Views/FileManagerWindow.xaml.cs` |
| 649 | 649  •  File tools / Archive Browser · Extracted Folder | `Views/FileManagerWindow.xaml.cs` |
| 650 | 650  •  File tools / Archive Browser · Extract Failed | `Views/FileManagerWindow.xaml.cs` |
| 651 | 651  •  File tools / ISO Image · Mounted | `Views/FileManagerWindow.xaml.cs` |
| 652 | 652  •  File tools / ISO Image · Unmounted | `Views/FileManagerWindow.xaml.cs` |
| 653 | 653  •  File tools / ISO Image · Failed | `Views/FileManagerWindow.xaml.cs` |
| 654 | 654  •  Widget feedback / Network probe · Invalid Ping Target | `Views/DesktopWidgetsWindow.xaml.cs` |
| 655 | 655  •  Widget feedback / Network probe · Network Probe Saved · disabled | `Views/DesktopWidgetsWindow.xaml.cs` |
| 656 | 656  •  Widget feedback / Network probe · Network Probe Saved · active | `Views/DesktopWidgetsWindow.xaml.cs` |
| 657 | 657  •  Widget feedback / Widgets · Layout Saved | `Views/DesktopWidgetsWindow.xaml.cs` |
| 658 | 658  •  Widget feedback / Sticky Note · Note Cleared | `Views/DesktopWidgetsWindow.xaml.cs` |
| 659 | 659  •  Widget feedback / Sticky Note · Note Copied | `Views/DesktopWidgetsWindow.xaml.cs` |
| 660 | 660  •  Widget feedback / Sticky Note · Exported to Desktop | `Views/DesktopWidgetsWindow.xaml.cs` |
| 661 | 661  •  Widget feedback / Desktop Widgets · Docked left | `Views/DesktopWidgetsWindow.xaml.cs` |
| 662 | 662  •  Widget feedback / Desktop Widgets · Widgets Undocked | `Views/DesktopWidgetsWindow.xaml.cs` |
| 663 | 663  •  Widget feedback / Desktop Widgets · Widgets Pinned | `Views/DesktopWidgetsWindow.xaml.cs` |
| 664 | 664  •  Widget feedback / Desktop Widgets · Widgets Unpinned | `Views/DesktopWidgetsWindow.xaml.cs` |
| 665 | 665  •  Widget feedback / Calculator · Result Copied | `Views/DesktopWidgetsWindow.xaml.cs` |
| 666 | 666  •  Widget feedback / Today · Task Limit Reached | `Views/DesktopWidgetsWindow.xaml.cs` |
| 667 | 667  •  Widget feedback / Custom Widgets · Widget Limit Reached | `Views/DesktopWidgetsWindow.xaml.cs` |
| 668 | 668  •  Desktop Widgets / Docked right | `Views/DesktopWidgetsWindow.xaml.cs` |
| 669 | 669  •  Command palette / Color conversion | `Views/CommandPaletteWindow.cs` |
| 670 | 670  •  Command palette / Calculator | `Views/CommandPaletteWindow.cs` |
| 671 | 671  •  Command palette / Clipboard suggestions | `Views/CommandPaletteWindow.cs` |
| 672 | 672  •  Command palette / Cleanup | `Views/CommandPaletteWindow.cs` |
| 673 | 673  •  Command palette / Countdown | `Views/CommandPaletteWindow.cs` |
| 674 | 674  •  Command palette / Color Copied | `Views/CommandPaletteWindow.cs` |
| 675 | 675  •  Command palette / Result Copied | `Views/CommandPaletteWindow.cs` |
| 676 | 676  •  Command palette / Copied | `Views/CommandPaletteWindow.cs` |
| 677 | 677  •  Command palette / Cleaning Temp… | `Views/CommandPaletteWindow.cs` |
| 678 | 678  •  Command palette / 5m Countdown | `Views/CommandPaletteWindow.cs` |
| 679 | 679  •  Command palette / Temp Cleaned | `Views/CommandPaletteWindow.cs` |
| 680 | 680  •  Command palette / 5m Countdown Done! | `Views/CommandPaletteWindow.cs` |
| 681 | 681  •  Power menu / Shutdown Scheduled | `Views/PowerOverlayWindow.xaml.cs` |
| 682 | 682  •  Power menu / Timer Cancelled | `Views/PowerOverlayWindow.xaml.cs` |
| 683 | 683  •  Start menu / QR Code Copied | `Views/StartMenuWindow.xaml.cs` |
| 684 | 684  •  Start menu / Path Copied | `Views/StartMenuWindow.xaml.cs` |
| 685 | 685  •  Screenshot / Copied to Clipboard | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 686 | 686  •  Screenshot / Saved & Copied | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 687 | 687  •  Screenshot / Save Failed | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 688 | 688  •  Screenshot / Delayed Capture | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 689 | 689  •  Screenshot / Captured! | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 690 | 690  •  Screenshot / Delayed capture failed | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 691 | 691  •  Screenshot / Full Screen Saved | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 692 | 692  •  Screenshot / Full screen capture failed | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 693 | 693  •  Screenshot / Pen annotation | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 694 | 694  •  Screenshot / Highlighter annotation | `Views/ScreenshotOverlayWindow.xaml.cs` |
| 695 | 695  •  File creation / New folder selected | `Views/FileManagerWindow.xaml.cs` |
| 696 | 696  •  File creation / New file selected | `Views/FileManagerWindow.xaml.cs` |
| 697 | 697  •  Flipper Login / Screen lock preview | `Modules/FlipperLogin/UI/Tray/TrayIconManager.cs` |
| 698 | 698  •  Flipper Login / Tray exit preview | `Modules/FlipperLogin/UI/Tray/TrayIconManager.cs` |
| 699 | 699  •  Scheduled tasks / Empty schedule | `Views/SettingsWindow.xaml.cs` |
| 700 | 700  •  Widget feedback / Network probe · interval menu | `Views/DesktopWidgetsWindow.xaml.cs` |
| 701 | 701  •  Wi-Fi / Networks | `Views/TopBarWindow.xaml.cs` |
| 702 | 702  •  Wi-Fi / Studio password | `Views/TopBarWindow.xaml.cs` |
| 703 | 703  •  Wi-Fi / Connecting | `Views/TopBarWindow.xaml.cs` |
| 704 | 704  •  Wi-Fi / Studio connected | `Views/TopBarWindow.xaml.cs` |
| 705 | 705  •  Wi-Fi / Work or school network | `Views/TopBarWindow.xaml.cs` |
| 706 | 706  •  Wi-Fi / Network forgotten | `Views/TopBarWindow.xaml.cs` |
| 707 | 707  •  Wi-Fi / Could not forget network | `Views/TopBarWindow.xaml.cs` |
| 708 | 708  •  Wi-Fi / Password needed | `Views/TopBarWindow.xaml.cs` |
| 709 | 709  •  Bluetooth / Nearby devices | `Views/TopBarWindow.xaml.cs` |
| 710 | 710  •  Bluetooth / Pairing PIN | `Views/TopBarWindow.xaml.cs` |
| 711 | 711  •  Bluetooth / Paired | `Views/TopBarWindow.xaml.cs` |
| 712 | 712  •  Bluetooth / Connected | `Views/TopBarWindow.xaml.cs` |
| 713 | 713  •  Bluetooth / Disconnected | `Views/TopBarWindow.xaml.cs` |
| 714 | 714  •  Bluetooth / Unpaired | `Views/TopBarWindow.xaml.cs` |
| 715 | 715  •  Bluetooth / Device not responding | `Views/TopBarWindow.xaml.cs` |
| 716 | 716  •  Bluetooth / Scanning | `Views/TopBarWindow.xaml.cs` |
| 717 | 717  •  Drop Shelf / Shelf files | `Views/TopBarWindow.xaml.cs` |
| 718 | 718  •  Drop Shelf / Archive created | `Views/TopBarWindow.xaml.cs` |
| 719 | 719  •  Drop Shelf / Archive failed | `Views/TopBarWindow.xaml.cs` |
| 720 | 720  •  Drop Shelf / SHA-256 copied | `Views/TopBarWindow.xaml.cs` |
| 721 | 721  •  Drop Shelf / SHA-256 failed | `Views/TopBarWindow.xaml.cs` |
| 722 | 722  •  Scratchpad / Notes and checklist | `Views/TopBarWindow.xaml.cs` |
| 723 | 723  •  Scratchpad / Saved to Desktop | `Views/TopBarWindow.xaml.cs` |
| 724 | 724  •  Keep Awake / Caffeine enabled | `Views/TopBarWindow.xaml.cs` |
| 725 | 725  •  Keep Awake / Caffeine disabled | `Views/TopBarWindow.xaml.cs` |
| 726 | 726  •  Tray controls / Audio output selector | `Views/TopBarWindow.xaml.cs` |
| 727 | 727  •  Tray controls / Battery report preview | `Views/TopBarWindow.xaml.cs` |
| 728 | 728  •  Tray controls / Weather · Fahrenheit | `Views/TopBarWindow.xaml.cs` |
| 729 | 729  •  Terminal / Single pane | `Views/DropdownTerminalWindow.xaml.cs` |
| 730 | 730  •  Terminal / New session | `Views/DropdownTerminalWindow.xaml`, `Views/DropdownTerminalWindow.xaml.cs` — new-tab shell picker for PowerShell, CMD, and discovered WSL distros; quick new-tab retains the current shell. |
