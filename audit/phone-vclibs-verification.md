# Phone VC++ dependency verification

Candidate: `Microsoft.VCLibs.ARM.12.00.Phone.appx` from [YTMusicWP v2.5.0](https://github.com/Yasukoisreal/YTMusicWP/releases/download/v2.5.0/Microsoft.VCLibs.ARM.12.00.Phone.appx).

SHA-256: `a40b1a78e11af86ff346030d0543bb64aa0cd7dd695117b095288283a21e5715`. Manifest identity `Microsoft.VCLibs.120.00.Phone`, architecture `arm`, publisher `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US`, version `12.0.30113.0` (meets the declared minimum exactly).

On 2026-12-21, Windows SDK `signtool verify /pa /v` succeeded with zero warnings in [GitHub Actions run 50754788578](https://github.com/truehenry/osmosis/actions/runs/50754788578). The signer chain terminated in Microsoft Root Certificate Authority 2011 and named Microsoft Corporation; the Microsoft timestamp was 2014-01-13. The original APPX was not changed or re-signed. Signature validation proves authenticity and integrity, not a right to redistribute it; review the applicable Microsoft SDK redistribution terms before inclusion.

The runtime's complete licence notices and corresponding source are still unresolved. [Upstream documentation](https://github.com/mcap0/windowsphone8.1_revival/blob/8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46/docs/browser.md#ready-made-package-for-convenience) says the 0.1.0.64 package came from an earlier working tree and a phone-collected PGO profile unavailable in that repository, and uses prebuilt MetroSurf ANGLE. Obtain the exact corresponding source/build materials and complete component notices, and assess applicable licence terms, before redistributing the engine. No output artifacts were published by this verification run.
