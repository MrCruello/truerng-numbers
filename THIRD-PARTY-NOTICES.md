# Third-party notices

| Component | Use | Licence |
|---|---|---|
| [Infinite Noise Numbers](https://github.com/MrCruello/infnoise-numbers) by MrCruello | This app is a port of it | MIT (`LICENSE`) |
| [infnoise](https://github.com/waywardgeek/infnoise) by Bill Cox and contributors | The Keccak code was ported from its C code | CC0 1.0 (`licenses/infnoise-CC0-1.0.txt`) |
| [GroovyMp3 / GroovyCodecs](https://github.com/jongoochgithub/GroovyCodecs) 0.1.3 by Jon Gooch, based on LAME and Jump3r | MP3 encoding, as an unmodified library | LGPL 3.0 (`licenses/LGPL-3.0.txt`, `licenses/GPL-3.0.txt`) |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) 12.2.2 | The window | MIT (`licenses/Avalonia-MIT.txt`) |
| [.NET](https://github.com/dotnet/runtime) 10 runtime and System.IO.Ports | Included in the `.exe` files | MIT |
| [ASP.NET Core](https://github.com/dotnet/aspnetcore) 10 | The web interface | MIT |
| Inter font, SkiaSharp/Skia, HarfBuzz, ANGLE | Come with Avalonia | OFL 1.1, MIT/BSD, MIT, BSD |

## Word lists

Included unmodified in `src/TrueRng.Core/WordLists`. The app shows their words with a capital if you ask it to.

| List | Author | Licence |
|---|---|---|
| English: [EFF large list](https://www.eff.org/deeplinks/2016/07/new-wordlists-random-passphrases) | Electronic Frontier Foundation, Joseph Bonneau, 2016 | CC BY 3.0 US or later; EFF now uses [CC BY 4.0](https://www.eff.org/copyright) (`licenses/CC-BY-4.0.txt`) |
| French | Tango, 2024 | CC0 1.0 (`licenses/infnoise-CC0-1.0.txt` has the same text) |
| German | Uli Fouquet, 2021 | CC BY 3.0 (`licenses/CC-BY-3.0.txt`) |
| Portuguese (Brazil) | drebs, 2019 | CC BY 3.0 (`licenses/CC-BY-3.0.txt`) |
| Spanish, Italian, Catalan | victordargallo, 2024 | CC BY 4.0 (`licenses/CC-BY-4.0.txt`) |

All but the English list come from the [diceware](https://github.com/ulif/diceware) project, whose `COPYRIGHT` file
gives these licences.

To use your own build of the MP3 library, change the `GroovyMp3` reference in
`src/TrueRng.Core/TrueRng.Core.csproj` and run `publish.sh`.
