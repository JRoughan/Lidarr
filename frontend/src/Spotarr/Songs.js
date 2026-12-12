import React, { useCallback, useEffect, useState } from 'react';
import Alert from 'Components/Alert';
import Button from 'Components/Link/Button';
import Link from 'Components/Link/Link';
import SpinnerButton from 'Components/Link/SpinnerButton';
import LoadingIndicator from 'Components/Loading/LoadingIndicator';
import ConfirmModal from 'Components/Modal/ConfirmModal';
import PageContent from 'Components/Page/PageContent';
import PageContentBody from 'Components/Page/PageContentBody';
import { kinds } from 'Helpers/Props';
import createAjaxRequest from 'Utilities/createAjaxRequest';
import DownloadSelectionModal from './DownloadSelectionModal';
import styles from './Songs.css';

const api = (url, options = {}) => createAjaxRequest({ url, ...options }).request;
const message = (xhr, fallback) => xhr.responseJSON?.message || fallback;

function Songs() {
  const [title, setTitle] = useState('');
  const [artist, setArtist] = useState('');
  const [albumReleasesOnly, setAlbumReleasesOnly] = useState(true);
  const [query, setQuery] = useState(null);
  const [results, setResults] = useState(null);
  const [searching, setSearching] = useState(false);
  const [library, setLibrary] = useState([]);
  const [loading, setLoading] = useState(true);
  const [roots, setRoots] = useState([]);
  const [profiles, setProfiles] = useState([]);
  const [rootId, setRootId] = useState(0);
  const [profileId, setProfileId] = useState(0);
  const [searchOnAdd, setSearchOnAdd] = useState(false);
  const [busy, setBusy] = useState(null);
  const [error, setError] = useState(null);
  const [notice, setNotice] = useState(null);
  const [filter, setFilter] = useState('');
  const [page, setPage] = useState(0);
  const [downloadAlbum, setDownloadAlbum] = useState(null);
  const [deleteSong, setDeleteSong] = useState(null);

  useEffect(() => {
    let active = true;
    Promise.all([api('/rootfolder'), api('/qualityprofile'), api('/spotarr/song')]).then(([folders, qualities, songs]) => {
      if (active) {
        setRoots(folders);
        setProfiles(qualities);
        setRootId(folders[0]?.id || 0);
        setProfileId(folders[0]?.defaultQualityProfileId || qualities[0]?.id || 0);
        setLibrary(songs);
        setLoading(false);
      }
    }).catch((xhr) => {
      if (active) {
        setError(message(xhr, 'Unable to load your library settings. Reload to try again.'));
        setLoading(false);
      }
    });
    return () => {
      active = false;
    };
  }, []);

  async function search(offset = 0, nextQuery = { title, artist, albumReleasesOnly }) {
    setSearching(true);
    setError(null);
    setResults(null);
    setQuery(nextQuery);
    try {
      setResults(await api('/spotarr/song/lookup', { data: { ...nextQuery, offset } }));
    } catch (xhr) {
      setError(message(xhr, 'Song search is unavailable. Please try again shortly.'));
    } finally {
      setSearching(false);
    }
  }

  async function add(song) {
    setBusy(song.recordingId);
    setError(null);
    setNotice(null);
    try {
      const added = await api('/spotarr/song', { method: 'POST', contentType: 'application/json',
        data: JSON.stringify({ recordingId: song.recordingId, rootFolderId: rootId, qualityProfileId: profileId, searchForSong: searchOnAdd, albumReleasesOnly: query.albumReleasesOnly }) });
      setLibrary(await api('/spotarr/song'));
      setNotice(`Added “${added.title}”. ${searchOnAdd ? 'A download search is queued.' : 'The song is now monitored.'}${added.artistMonitored ? '' : ' This artist is unmonitored, so automatic RSS downloads are paused.'}`);
    } catch (xhr) {
      setError(message(xhr, 'Unable to add this song. Please try again.'));
    } finally {
      setBusy(null);
    }
  }

  async function changeSong(song, action) {
    setBusy(song.recordingId);
    setError(null);
    try {
      if (action === 'ignore') {
        await api(`/spotarr/song/${song.trackId}`, { method: 'DELETE' });
        setLibrary(await api('/spotarr/song'));
        setNotice(`Stopped monitoring “${song.title}”. Existing files are kept.`);
      } else {
        await api('/command', { method: 'POST', contentType: 'application/json',
          data: JSON.stringify({ name: 'AlbumSearch', albumIds: [song.albumId] }) });
        setNotice(`Download search queued for “${song.title}” and other selected songs in its release.`);
      }
    } catch (xhr) {
      setError(message(xhr, 'Unable to update this song.'));
    } finally {
      setBusy(null);
    }
  }

  const deleteFile = useCallback(async() => {
    if (busy) {
      return;
    }
    setBusy(deleteSong.recordingId);
    setError(null);
    try {
      await api(`/spotarr/song/${deleteSong.trackId}/file?trackFileId=${deleteSong.trackFileId}`, { method: 'DELETE' });
      setNotice(`Deleted “${deleteSong.title}” from the shared music folder and stopped monitoring it in Spotarr.`);
      setDeleteSong(null);
      setLibrary(await api('/spotarr/song'));
    } catch (xhr) {
      setDeleteSong(null);
      setError(message(xhr, 'Unable to delete this song. Refresh your songs before trying again.'));
    } finally {
      setBusy(null);
    }
  }, [busy, deleteSong]);

  const cancelDelete = useCallback(() => {
    if (!busy) {
      setDeleteSong(null);
    }
  }, [busy]);

  const wanted = new Set(library.filter((song) => song.monitored || song.hasFile).map((song) => song.recordingId));
  const filtered = library.filter((song) => `${song.title} ${song.artist}`.toLowerCase().includes(filter.toLowerCase()));
  const pageCount = Math.max(1, Math.ceil(filtered.length / 30));
  const currentPage = Math.min(page, pageCount - 1);

  return (
    <PageContent title="Songs">
      <PageContentBody>
        <div className={styles.content}>
          <h1>Find and add songs</h1>
          <p className={styles.intro}>Search for a song, choose the recording you want, and add it to your library.</p>
          <form className={styles.search} onSubmit={(event) => {
            event.preventDefault();
            search();
          }}
          >
            <label className={styles.field}>Song title
              <input required={true} minLength={2}
                maxLength={200} value={title}
                placeholder="e.g. Blinding Lights"
                onChange={(event) => setTitle(event.target.value)}
              />
            </label>
            <label className={styles.field}><span>Artist <span className={styles.hint}>(optional)</span></span>
              <input maxLength={200} value={artist}
                placeholder="e.g. The Weeknd" onChange={(event) => setArtist(event.target.value)}
              />
            </label>
            <button className={styles.searchButton} type="submit"
              disabled={searching || title.trim().length < 2}
            >
              {searching ? 'Searching…' : 'Search songs'}
            </button>
            <div className={styles.searchOptions}>
              <label className={styles.check}>
                <input type="checkbox" checked={albumReleasesOnly}
                  disabled={searching}
                  onChange={(event) => setAlbumReleasesOnly(event.target.checked)}
                />
                Album releases only
              </label>
              <span className={styles.hint}>Exclude releases tagged as live or remixes, and recordings marked as live, remixes, or demos.</span>
            </div>
          </form>
          {error ? <Alert kind={kinds.DANGER}>{error}</Alert> : null}
          {notice ? <Alert kind={kinds.SUCCESS}>{notice}</Alert> : null}
          {!loading && !roots.length ? (
            <Alert kind={kinds.WARNING}>Choose a music library folder in <Link to="/settings/mediamanagement">Media Management</Link> before adding your first song. You can search now.</Alert>
          ) : null}
          <div className={styles.preferences}>
            <label className={styles.field}>Library folder
              <select value={rootId} disabled={loading || !!busy}
                onChange={(event) => {
                  const id = Number(event.target.value);
                  setRootId(id);
                  setProfileId(roots.find((r) => r.id === id).defaultQualityProfileId);
                }}
              >
                {roots.length ? null : <option value={0}>Set up a library folder</option>}
                {roots.map((root) => <option key={root.id} value={root.id}>{root.path}</option>)}
              </select>
            </label>
            <label className={styles.field}>Default quality
              <select value={profileId} disabled={loading || !!busy}
                onChange={(event) => setProfileId(Number(event.target.value))}
              >
                {profiles.map((profile) => <option key={profile.id} value={profile.id}>{profile.name}</option>)}
              </select>
            </label>
            <label className={styles.check}>
              <input type="checkbox" checked={searchOnAdd}
                disabled={!!busy}
                onChange={(event) => setSearchOnAdd(event.target.checked)}
              />
              Search download sources after adding
            </label>
          </div>
          {searching ? <LoadingIndicator /> : null}
          {results && !searching ? (
            <section aria-label="Song search results" className={styles.section}>
              <h2>Search results <span className={styles.hint}>({results.totalRecords})</span></h2>
              <p className={styles.hint}>{query.albumReleasesOnly ? 'Album releases only. Results depend on MusicBrainz tagging; turn off the filter to find other versions.' : 'All release types. Live performances, remixes, and edits appear separately.'}</p>
              {results.records.length ? null : <p>No songs found. Try a shorter title, remove the artist filter, or turn off Album releases only.</p>}
              {results.records.map((song) => (
                <div className={styles.row} key={song.recordingId}>
                  <div className={styles.song}>
                    <strong>{song.title}</strong><span>{song.artist}</span>
                    <span className={styles.hint}>{[song.disambiguation, song.firstReleaseDate, song.duration ? `${Math.floor(song.duration / 60000)}:${String(Math.floor(song.duration / 1000) % 60).padStart(2, '0')}` : null, song.releaseTitle].filter(Boolean).join(' · ')}</span>
                  </div>
                  <SpinnerButton kind={wanted.has(song.recordingId) ? kinds.DEFAULT : kinds.PRIMARY}
                    isDisabled={!!busy || !rootId || !profileId || wanted.has(song.recordingId)}
                    isSpinning={busy === song.recordingId} onPress={() => add(song)}
                  >{wanted.has(song.recordingId) ? 'Added' : 'Add song'}</SpinnerButton>
                </div>
              ))}
              <div className={styles.paging}>
                <Button isDisabled={results.offset === 0} onPress={() => search(Math.max(0, results.offset - 25), query)}>Previous results</Button>
                <Button isDisabled={results.offset + 25 >= results.totalRecords || results.offset >= 1000} onPress={() => search(results.offset + 25, query)}>Next results</Button>
              </div>
            </section>
          ) : null}
          <section aria-label="Your songs" className={styles.section}>
            <div className={styles.libraryHeading}><h2>Your songs <span className={styles.hint}>({library.length})</span></h2>
              <label className={styles.field}>Filter your songs
                <input value={filter} placeholder="Title or artist"
                  onChange={(event) => {
                    setFilter(event.target.value);
                    setPage(0);
                  }}
                />
              </label>
              <Button isDisabled={loading || !!busy} onPress={async() => {
                try {
                  setLibrary(await api('/spotarr/song'));
                } catch (xhr) {
                  setError(message(xhr, 'Unable to refresh songs.'));
                }
              }}
              >Refresh</Button>
            </div>
            <p className={styles.hint}>Downloaded songs and songs you are monitoring. Ignore keeps the file; Delete file removes it from the shared music folder.</p>
            {loading ? <LoadingIndicator /> : null}
            {!loading && !library.length ? <p>Your library starts with a song. Search above to add your first one.</p> : null}
            {!loading && library.length > 0 && !filtered.length ? <p>No songs match your filter.</p> : null}
            {filtered.slice(currentPage * 30, (currentPage + 1) * 30).map((song) => (
              <div className={styles.row} key={song.trackId}>
                <div className={styles.song}><strong>{song.title}</strong><span>{song.artist}</span>
                  <Link className={styles.hint} to={`/album/${song.albumForeignId}`}>{song.albumTitle}</Link>
                </div>
                <span className={styles.status}>{song.hasFile ? 'In library' : 'Wanted'}{song.monitored ? '' : ' · Not monitored'}{song.monitored && !song.artistMonitored ? ' · RSS paused' : ''}</span>
                <div className={styles.actions}>
                  {song.monitored ? <Button isDisabled={!!busy} onPress={() => changeSong(song, 'search')}>Search</Button> : null}
                  {song.monitored ? <Button onPress={() => setDownloadAlbum(song.albumId)}>Download files</Button> : null}
                  {song.monitored ? <Button isDisabled={!!busy} onPress={() => changeSong(song, 'ignore')}>Ignore</Button> : null}
                  {song.hasFile ? (
                    <Button kind={kinds.DANGER} isDisabled={!!busy}
                      onPress={() => setDeleteSong(song)}
                    >Delete file</Button>
                  ) : null}
                </div>
              </div>
            ))}
            {pageCount > 1 ? <div className={styles.paging}>
              <Button isDisabled={currentPage === 0} onPress={() => setPage(currentPage - 1)}>Previous songs</Button>
              <span>{currentPage + 1} / {pageCount}</span>
              <Button isDisabled={currentPage + 1 >= pageCount} onPress={() => setPage(currentPage + 1)}>Next songs</Button>
            </div> : null}
          </section>
          <p className={styles.hint}>Music metadata from MusicBrainz. Configure indexers and a download client in Settings to download songs. <Link to="/library">Browse artists and albums</Link></p>
        </div>
        {downloadAlbum ? (
          <DownloadSelectionModal albumId={downloadAlbum} isOpen={true}
            onModalClose={() => setDownloadAlbum(null)}
          />
        ) : null}
        {deleteSong ? (
          <ConfirmModal isOpen={true} kind={kinds.DANGER}
            title="Delete song file?"
            confirmLabel="Delete file" isSpinning={!!busy}
            message={<div>
              <p>Delete “{deleteSong.title}” by {deleteSong.artist}?</p>
              <p>This removes the shared file used by Spotarr, Lidarr, and Plex. Your configured recycle bin will be used if enabled.</p>
              <p>Spotarr will stop monitoring this song. Lidarr has separate monitoring settings and may download it again.</p>
              <p className={styles.filePath}>{deleteSong.path}</p>
            </div>}
            onConfirm={deleteFile} onCancel={cancelDelete}
          />
        ) : null}
      </PageContentBody>
    </PageContent>
  );
}

export default Songs;
