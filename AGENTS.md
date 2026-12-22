# Working on Haven

These rules are for everyone who changes this repository, people and AI agents.

## Commits

**One change, one commit.** If the message needs the word "and", it is probably two commits.

- A fix, a feature, a cleanup and a formatting change each get their own commit, even when they touch the same file.
- The tests of a change belong in the same commit.
- Every commit builds and passes the tests on its own.
- The first line says what Haven does now, such as `Show skies that start above the ground`. If the reason is not obvious, the text below it says what was wrong.
- Do not add "Co-Authored-By" or "Generated with" lines.
- Read `git diff --staged` before you commit. Leave out everything that does not belong to the change.

## Build and test

```sh
dotnet build HavenStudio.sln
dotnet test HavenStudio.sln --filter "Category!=Corpus"
```

The build must have no errors and no new warnings. The `Corpus` tests read a local copy of the game. Run them only when its owner agrees.

## Code

- Look for code that already does the job before you write new code.
- Keep the change small. Do not clean up code that has nothing to do with it.
- Use clear names. A comment explains why, not what the code already says.
- Delete code that is no longer used.
- Do not hide errors. Catch only what you can handle, and log it or show it to the user.

## Preventing bugs

- **Find the cause first.** Do not work around a bug that you cannot explain.
- **Add a test** that fails without the fix.
- **Check more than one stage.** Stages do the same thing with different commands and options, so a fix for one can miss or break others.
- **Do not guess file formats.** Check a field against real files or the code of the game. If its meaning is unknown, keep its value and say so.
- **Do not lose data.** A file that is read and saved without a change must stay the same, byte for byte.
- **Mind the byte order.** PS3 files are big-endian. Files of the Arcade version are little-endian.
- **Edits need undo**, and they must mark the map as unsaved.
- **Keep the window responsive.** Slow work does not run on the UI thread, and its result is dropped when another stage was opened in the meantime.

## Game files

- Never test on the real game files. Copy the stage to a temporary folder first.
- Do not add game files to the repository, or models and textures taken from them. Tests build their own small files, see `HavenStudio.Tests/TestSupport`.

## For AI agents

- Commit only when you are asked to, and never push on your own.
- Do not change `README.md` unless you are asked to.
- Say what you tested and what you did not. Do not call something fixed when you have not checked it.
