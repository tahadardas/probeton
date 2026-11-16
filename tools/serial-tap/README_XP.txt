PROBETON SERIAL TAP  -  passive, listen-only (Windows XP SP3 / .NET Framework 4.0 or newer)

WHAT IT DOES
  Records every byte seen on one or two COM ports with a millisecond timestamp into captures\tap-*.csv.
  The program has no code path that transmits. It does not drive DTR/RTS.

WHAT IT CANNOT DO
  It cannot listen on the port that probeton.exe already has open (Windows gives a COM port to one program only).
  Use a hardware Y-tap (or RS-232 splitter) so that a SECOND port receives a copy of each direction:
     monitor COM-A  RX pin  <-  PC TX line   (PC -> PLC)
     monitor COM-B  RX pin  <-  PLC TX line  (PLC -> PC)
     signal ground tied together. Do NOT connect the monitor's TX pin to anything.
  A one-direction capture is possible with just --a or --b.

STEPS  (every choice in the menu is a number)
  1. Copy this whole folder to the monitor machine (an XP PC with two free COM/USB-serial ports, or a laptop).
  2. Double-click Start-SerialTap.bat. It looks for PROBETON.INI (drag the INI file onto the .bat, or put it in this
     folder, its parent, or C:\Probeton) and reads [OMRON] Settings and Port, so the speed/parity/bits match the
     legacy program exactly (now: 19200,E,7,2 and Port=6). If the INI is missing or invalid it says so and uses 19200,E,7,2.
  3. Menu: 1 = Start capture, 2 = Show COM ports, 3 = Change settings, 4 = Rebuild, 5 = Instructions, 0 = Exit.
     Wrong input never stops the program: it just asks again.
  4. In "Start capture" you see the ports as numbers. The Probeton production port (COM6) is marked BLOCKED and cannot
     be chosen; the program itself also refuses to open it.
  5. Let the operator run normal production while capturing: idle, start batch, weighing, mixing, discharge, stop.
  6. Press Q. Open Propeton Next > Tools > Serial capture analysis and load the CSV from the captures folder.

EXIT CODES of ProbetonSerialTap.exe: 0 ok, 1 could not open a port, 2 bad option or bad INI value, 3 port not on this PC,
  4 refused: it is the production port. Nothing is ever transmitted in any case, and no capture file is created on errors 2-4.

REQUIREMENTS: Windows XP SP3 + .NET Framework 4.0 (or newer). No other software.
TESTED: menu logic and option validation tested on Windows 11 cmd with a stub; the real exe has not been run against real
  COM ports and has not been run on Windows XP itself.

ALTERNATIVE (software only): Sysinternals Portmon 3.03 runs on XP and logs a port's traffic through a filter driver.
  Installing a driver on a production PC carries risk - prefer the hardware tap. Portmon's text export can be loaded by the analyzer too.
