# AniList Sync for Shoko

A [Shoko Server](https://shokoanime.com) plugin that marks the anime you watch on [AniList](https://anilist.co).

It uses **only Shoko's own AniList links**, episode by episode. If Shoko has no link for an episode, nothing is marked. There is no second mapping file that could guess wrong.

Needs Shoko Server 6.0 or newer with Shoko's AniList plugin, which makes the links.

## Install

1. In Shoko, open **Settings > Plugin Management > Repositories** and add:

   ```
   https://raw.githubusercontent.com/72656E616E/shoko-anilist-sync/metadata/manifest.json
   ```

2. Install **AniList Sync** and restart Shoko.

If you use another plugin that writes to AniList, disable it first. Two writers would send the same watches.

## Set up

1. Open the **AniList Sync** page from Shoko's plugin pages, or go to `http://localhost:8111/plugin/anilist-sync/`. Sign in to the Shoko Web UI first, as an administrator.
2. On [anilist.co/settings/developer](https://anilist.co/settings/developer), create a client. As redirect URL, copy the one the page shows. For a local server it is:

   ```
   http://localhost:8111/plugin/anilist-sync/oauth/callback
   ```

3. Enter the client ID and secret on the page, save, and press **Connect AniList**.

The watches of the Shoko user who pressed **Connect** go to that AniList account.

## Try before sending

**Dry run is on by default.** The plugin reads your AniList list and writes to Shoko's log what it would send. Nothing changes on AniList.

Press **Preview past watches** to see every entry before anything is sent: the current status and progress, the new ones, and the Shoko episodes behind each. Episodes with no AniList link are listed too. When the preview looks right, turn dry run off and press **Send**.

## Rules

- Each Shoko episode updates the AniList entry it is linked to, with that entry's episode number. One AniDB anime can be linked to several entries: One Piece episodes go to `21`, and its special 23 goes to `21485`, episode 1.
- Progress is the highest linked episode you watched. It never goes down.
- Status and progress of entries that are completed, dropped or being rewatched are not changed.
- Other entries become **watching**, or **completed** when the progress reaches the entry's number of episodes.
- **Dates:** the start date is the first watch and the end date the last one, for the episodes of that entry. They are only filled in when AniList has none. Shoko keeps only the last time each episode was watched, and episodes marked in bulk have the day they were marked.
- **Planning:** the history sync adds anime that has files in your library, has an AniList link, is not started and is not on your list. This can be turned off.
- **Scores:** your Shoko rating (1 to 10) becomes the AniList score, and wins over a different score there, also on completed and dropped entries. The series rating goes to the entries of the normal episodes. An entry that only specials link to takes the rating of those episodes. Removing a rating in Shoko does not remove the score. This can be turned off.
- Notes are not touched. Sending the same thing again changes nothing.
- There is no undo.

**Background sync** (off by default) runs the history sync every 10 minutes, every hour, once a day or once a week, without a preview. The time of the last run is kept, so restarting Shoko does not reset the schedule; a run that is due starts five minutes after Shoko does. It finds what live sync does not see, such as new AniList links. The rules above apply, and so does dry run. An entry you delete on AniList is added again, and a score you change there goes back to your Shoko rating.

**Live sync** sends a new watch about ten seconds later, together with others that arrive at the same time. A new rating is sent the same way. A watch or rating imported from AniDB's MyList is not sent: use the history sync, which has a preview. A watch that could not be sent, for example while offline, is not retried: the history sync covers it too.

## Secrets

The client secret and the access token are kept in Shoko's configuration folder, in plain text like other plugin settings. Shoko's API masks them, and the plugin does not log them. An AniList token lasts one year; after that, connect again.

## Development

```sh
dotnet test tests
```

To release, set `<Version>` in `source/Shoko.Plugin.AnilistSync.csproj`, then push a tag with the same number, such as `v0.1.0`. GitHub Actions builds the zip, creates the release and updates the manifest on the `metadata` branch.
