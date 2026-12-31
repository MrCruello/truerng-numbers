# TrueRNG Numbers

A Windows app that turns a [ubld.it TrueRNG3](https://ubld.it/) USB stick into random numbers, keys, white noise
and one-time pads. There is a window (`TrueRngNumbers.exe`), a command-line tool (`truerng-cli.exe`) and an
optional [web interface](docs/web-interface.md).

This is a port of [Infinite Noise Numbers](https://github.com/MrCruello/infnoise-numbers) by MrCruello, which does
the same for the Infinite Noise TRNG. It is unofficial and not connected with ubld.it.

![Integers tab](docs/integers.png)

> **Status:** the self-test has passed on a real TrueRNG3 on Windows, at about the speed the vendor states. The
> automated tests use a simulated stick, and the Windows service has not been tried with a real one. Sticks and PCs
> vary, so run the self-test on yours before relying on the output.

## What it makes

| Tab | Results |
|---|---|
| Integers | Any range up to 4096 bits, optionally without repeats |
| Decimals | Uniform, normal or exponential, with chosen decimal places |
| Games | Dice (`3d6+2`), coins, cards, lottery draws |
| Keys | Passwords, Diceware passphrases, PINs, hex/Base64/binary bytes, UUIDs |
| Primes | Primes and integers up to 4096 bits |
| White noise | WAV, FLAC or MP3 of a chosen length |
| One-time pad | Matching OUT and IN booklets, as PDF or text |

## Getting started

1. Get the programs: download them from this repository's Releases or Actions page, or install the .NET 10 SDK and
   run `publish.sh` (in Git Bash on Windows). .NET is not needed to run them.
2. Plug in the stick. Windows 10 and 11 have the driver built in, and the stick appears in Device Manager as a
   COM port.
3. Open the **Device** tab and choose **Run self-test**.

The `.exe` files are not code-signed, so Windows SmartScreen may warn about them the first time.

Without a stick, the app refuses to generate anything unless you turn on **demo mode**. Demo results are
simulated and are marked as such in the window, in file names, in text files and on every pad page.

## White noise

The vendor rates the stick at over 400,000 bits per second. The app uses half of that (see
[How it works](#how-it-works)), so true random audio takes longer to make than to play: about 3 min 30 s for a
minute of 44.1 kHz mono, and twice that for stereo. The app shows an estimate first. **Fast** mode stretches the
entropy with Keccak. It sounds the same, but it is hardware-seeded rather than true random. WAV and FLAC keep the
exact samples; MP3 is lossy. Random noise hardly compresses, so FLAC files are nearly as large as WAV, but they
carry a checksum and have no 4 GB limit.

## Diceware passphrases

![Diceware passphrase](docs/diceware.png)

The stick replaces the dice: every word is drawn evenly from a list, and repeats are allowed. Six words give
about 78 bits of entropy.

| Language | Code | Words | List |
|---|---|---|---|
| English | `en` | 7,776 | EFF large list |
| French | `fr` | 7,776 | Made by Tango for Tails and Tor |
| German | `de` | 7,776 | `diceware` project |
| Portuguese (Brazil) | `pt-br` | 7,776 | `diceware` project |
| Spanish | `es` | 8,192 | `diceware` project |
| Italian | `it` | 8,192 | `diceware` project |
| Catalan | `ca` | 8,192 | `diceware` project |

For another language, use **Your own list** (`--wordlist`): a UTF-8 text file with one word per line, with or
without dice numbers. Lists with repeated words or under 1,000 words are refused. So are separators that could
make two different draws look the same, because the shown strength would then be too high.

"Diceware" is a trademark of Arnold G. Reinhold, who invented the method. This app is not connected with him.

## One-time pads

![One-time pad tab](docs/one-time-pad.png)

Every pad comes as two files with the same pages: `-1-OUT` for the sender and `-1-IN` for the receiver. The
reply option adds a second pair (`-2-…`) for the other direction. To print a booklet, print double-sided,
flip on the short edge, then fold and staple the stack.

A one-time pad is only as good as its handling:

- Use each page once, then destroy it. Reuse breaks the secrecy.
- Hand the partner copy over in person.
- Keep the files off synced folders and backups. Printers can store copies, and deleting a file from an SSD
  may not erase it.
- A pad hides the text only. It does not show whether a message was altered.

Fast mode is not offered for pads. The app makes pads and does not encrypt messages.

## Command line

```
truerng-cli int --min 1 --max 49 --count 6 --unique --sort
truerng-cli password --length 24 --count 5
truerng-cli diceware --lang fr --words 7 --separator hyphen
truerng-cli prime --bits 2048 --hex
truerng-cli noise --length 00:01:00 --out noise.wav
truerng-cli otp --pages 50 --charset letters --out pad.pdf
truerng-cli selftest
truerng-cli serve --port 8080 --public-url https://rng.example.com
```

`truerng-cli devices` lists the connected sticks, and `--port-name COM5` chooses one. Run `truerng-cli --help` for
every option. Exit codes: 0 success, 1 device or file error (or a failed self-test), 2 bad options, 130 cancelled.

## Web interface

The app can serve a web page on a port you choose, for use behind your own reverse proxy. It is off by default,
listens on the PC itself only and **has no sign-in**, so the proxy must provide one. It can run from the window,
from the command line or as a Windows service. See [the guide](docs/web-interface.md), which has examples for
Caddy and nginx.

## How it works

1. The app finds the stick's COM port by its USB ID (`04D8:F5FE`), so it never opens or reads any other serial
   device. It then turns on DTR, the signal that makes the stick send.
2. The first 4,096 bytes are checked before anything is generated.
3. All data goes through the two continuous health tests of NIST SP 800-90B (repeated bytes, and one value turning
   up too often), plus a check for repeated blocks. Any fault stops generation. There is no fallback to another
   generator.
4. Every 64 bytes from the stick go through Keccak-1600, which gives 32 bytes of output.
5. Generators redraw out-of-range values, so there is no modulo bias.

### What the app can't check

The Infinite Noise stick sends raw circuit noise, so the original app can measure its entropy. The TrueRNG3 mixes
and whitens its data *inside the stick*, which makes that impossible from outside. The health tests and self-test
catch a stick that is stuck, repeating, clearly biased or unplugged. They would not notice one whose output looks
random but isn't.

So "true random" here rests on the vendor's description of the hardware. As a margin, the app credits the stick
with only half the entropy it claims, 4 bits per byte, which is why two bytes go in for each byte that comes out.

Older TrueRNG models share the TrueRNG3's USB ID, so the app can't tell them apart. They may work, but slower.

Primes above 512 bits are found by searching upwards from a random start, as OpenSSL does. All primes are
probable primes that pass 40 Miller–Rabin rounds.

This is a hobby project that has had no independent security review.

## Development

```
dotnet test tests/TrueRng.Tests
```

The tests run on Windows, Linux and macOS; the app reads a real stick on Windows only. `tests/reference` holds the
C program that produced the Keccak reference values. Set `TRUERNG_SCREENSHOTS` to a folder to have the tests save a
picture of each tab.

## Licence

The code is under the [MIT licence](LICENSE), as is the original. The components it includes keep their own
licences, among them the LGPL 3.0 MP3 encoder. They are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
