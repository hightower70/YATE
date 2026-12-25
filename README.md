# YATE
Yet Another TVC Emulator

The Videoton TV Computer (TVC) is a retro computer produced by Videoton in Hungary in the eighties. it is based on a Zilog Z80 CPU, 32/64k RAM and 6845 CRTC. It has various expansion possibilities via Cartridge or Expansion slot.

There are many emulators for this computer but I wanted an open source emulator and I was also wondering if C#, WPF is powerful enough to write a full emulator. I also thought it important to emulate the computer's expansion capability at the emulator software level, using DLLs to emulate each expansion.

The emulator is still at the developement stage, the debugger is very basic and some features (pl. sound emulation) is not accurate. 

## Several emulators at the same time
`YATE.AvaloniaHost --config station1` starts the emulator with a settings file of its own, so each window can have its own cards. A name without a folder is in YATE's settings folder (`%APPDATA%\YATE` on Windows, `~/.config/YATE` elsewhere), where the key maps and saved games are shared; a path is used as it is. A new file starts as a copy of the usual settings, and the window's title shows its name.

The serial card and the 8 line multiplexer can be joined over TCP, on one computer or on a network. Set one end to "TCP: wait for a client" and the other to "TCP: connect to server" with the name or IP address of the first computer and the same port. Between two computers also turn on "Other computers can connect" at the end that waits, and let YATE through its firewall. There is no password and nothing is encrypted, so use it only on a network you trust.

Here is the screenshot of the emulator:
![YATE](https://user-images.githubusercontent.com/6670256/195602408-b50fb6da-3b3a-4b80-a1da-9a91e762df5b.png)
