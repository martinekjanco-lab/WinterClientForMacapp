WINTER CLIENT - macOS (MacBook / iMac)
1. Upload everything (including the .github folder) to a NEW GitHub repo.
2. Open Actions > Build Mac App > download the artifact:
   - WinterClient-mac-osx-arm64  -> Apple Silicon (M1/M2/M3/M4 MacBook or iMac)
   - WinterClient-mac-osx-x64    -> Intel Mac
   (Apple menu > About This Mac shows which chip you have.)
3. Unzip, drag WinterClient.app to Applications.
4. First launch: right-click the app > Open > Open (it is not notarized).
   If macOS says it is damaged, run in Terminal:
   xattr -cr /Applications/WinterClient.app
Admin: click "Admin" bottom right. Code is AdminPass in MainWindow.axaml.cs.
Game files live in ~/Library/Application Support/wintermc
