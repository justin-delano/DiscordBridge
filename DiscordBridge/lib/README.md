SQLNado.dll — the exact binary Playnite ships (MIT, Simon Mourier; assembly version 1.0.0.0, same file as in
justin-delano/PlayniteAchievements/source/packages). The plugin compiles against it and never copies it next to
itself: at runtime Playnite's own copy (plus its sqlite3.x86.dll) is used. The dashboard and tests run outside
Playnite, so they copy it and SQLNado falls back to Windows' winsqlite3.dll (FTS5 may be missing there → LIKE search).
