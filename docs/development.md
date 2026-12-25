# Development

[Back to the README](../README.md)

## Build it

    powershell -ExecutionPolicy Bypass -File build.ps1 -Test

This uses the compiler included with Windows. The tests only touch their own scratch data, including a throwaway power plan that is never switched to and is deleted again, never real settings, and refuse to run elevated. The build also makes `dist/PCOptimizer.zip`, ready to send: the app plus the note in `share`. To add a setting, add one entry in `src/Catalogue.cs`; its `Level` decides which levels include it. Its text for **More** goes in `src/Details.cs` under the same id; the tests fail if it is missing.

## Before sharing it widely

**Update button.** It stays hidden until you give it an address:

1. Put a small text file on a site you control, reachable over https: `{"Version":"1.0","Page":"https://same-site/where-to-get-it"}`. The page must be on the same site.
2. Set `Updates.Address` in `src/Tools.cs` to the address of that file, then build.

The button compares versions and offers to open the page. It never downloads a program by itself.

**Signing.** With a code signing certificate installed in Windows:

    .\build.ps1 -SignWith (Get-Item Cert:\CurrentUser\My\<thumbprint>)
