Experimental InstallShield LZW server replacement
==================================================

lzwserv.exe is a 32-bit Windows executable built for .NET Framework 4.
It is intended to be launched by the 32-bit Setup32.exe client.

Build on Windows with .NET Framework 4 installed:

  C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /nologo /target:winexe /platform:x86 /optimize+ /out:lzwserv.exe LzwServer.cs Dcl.cs

The DCL decoder is an altered implementation based on Mark Adler's blast;
its original license notice is included in Dcl.cs.

More Info: https://mikemdm.de/2026/12/13/16-bit-installshield-3-setup-on-modern-windows-11/
