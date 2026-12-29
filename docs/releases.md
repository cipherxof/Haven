# Releases

Haven updates itself from <https://github.com/cipherxof/Haven/releases>. The copies that people have rely on the points
below, so a release that does not follow them cannot be installed as an update.

1. Set the number in `HavenStudio/AssemblyInfo.cs`, for example `0.5.0`, and commit it.
2. Build a package for each system from a clean copy of that commit:

   ```sh
   dotnet publish HavenStudio -c Release -r win-x64 --self-contained false -o win-x64/HavenStudio
   dotnet publish HavenStudio -c Release -r linux-x64 --self-contained false -o linux-x64/HavenStudio
   ```

3. Put `dictionary.txt`, `dictionary-aliases.txt` and `commands.txt` next to the program.
4. Zip each folder `HavenStudio` as `win-x64.zip` and `linux-x64.zip`. On Linux, zip keeps the permission to run.
5. Publish them as a release whose tag is only the number, without a `v`. Haven offers the release that GitHub marks as
   the latest. Drafts and pre-releases are not offered.

## What Haven does with a release

- It asks `github.com/cipherxof/Haven/releases/latest` for the newest number, once at each start. This can be turned off
  in the preferences. A debug build does not ask.
- It loads the package only when the user says so. GitHub forwards the download to
  `release-assets.githubusercontent.com`, and Haven follows only to there. The file has to match the SHA-256 that
  `github.com` shows for it.
- It refuses a package whose `HavenStudio.dll` has another number than the tag.
- The new version is started from the folder `.update` in the folder of Haven, with `--install-update`. It waits until
  the old one is closed, puts its files in the place of the old ones, and starts there. If that fails, the old files are
  put back. These options must keep working, because older versions use them.
- Lists of names that were different are kept as `dictionary.txt.previous` and so on.
