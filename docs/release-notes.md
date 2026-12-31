Random numbers, passwords, Diceware passphrases, keys, primes, white noise (WAV/FLAC/MP3) and printable one-time-pad
booklets from a TrueRNG3 USB stick, for 64-bit Windows. A port of
[Infinite Noise Numbers](https://github.com/MrCruello/infnoise-numbers) by MrCruello.

The self-test has passed on a real TrueRNG3, but the Windows service has not been tried with one. Sticks and PCs vary,
so run the self-test on yours before relying on the output.

**To start**

1. Download `TrueRngNumbers-…-win-x64.zip` below and unzip it. .NET does not need installing.
2. Plug in the stick and open `TrueRngNumbers.exe`. For scripts, use `truerng-cli.exe`.
3. In the **Device** tab, choose **Run self-test**.

No stick? Turn on demo mode in the **Device** tab. Its results are simulated and marked as such.

The programs are not code-signed, so Windows SmartScreen may warn about them. To check your download, run
this in PowerShell and compare the result with `SHA256SUMS.txt`:

```powershell
Get-FileHash TrueRngNumbers-*-win-x64.zip
```
