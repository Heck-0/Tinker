# Steam Workshop upload

This folder is the workspace for MegaCrit's uploader,
[sts2-mod-uploader](https://github.com/megacrit/sts2-mod-uploader) (`ModUploader.exe`, from its releases page).

- `workshop.json` holds the title, the description (Steam BBCode), the visibility, the change note, the tags and
  the dependencies (BaseLib, Workshop item 3737335127). The uploader sets the visibility again on every upload,
  so change it here, not on the Steam website.
- `image.png` is the cover image. It's required and must be under 1 MB. An optional `previews/` folder holds
  more screenshots.
- `content/` is what gets uploaded. It isn't kept in git: `dotnet build -c Release -t:Workshop` fills it with the
  same files as `<game>\mods\tinker\`.
- `mod_id.txt` is written by the first upload, and later uploads use it to update the same item. Commit it.

To upload:

    dotnet build -c Release -t:Workshop
    ModUploader.exe upload -w <path to this folder>

Steam has to be running. Before you make an update, put what changed in `changeNote`.

To test the Workshop copy in game, move `<game>\mods\tinker` out first: the game disables a Workshop mod when
the same mod is installed locally at the same or a newer version.
