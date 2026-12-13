import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useLocation } from 'react-router-dom';
import Alert from 'Components/Alert';
import Icon from 'Components/Icon';
import Button from 'Components/Link/Button';
import Link from 'Components/Link/Link';
import SpinnerButton from 'Components/Link/SpinnerButton';
import LoadingIndicator from 'Components/Loading/LoadingIndicator';
import ConfirmModal from 'Components/Modal/ConfirmModal';
import PageContent from 'Components/Page/PageContent';
import PageContentBody from 'Components/Page/PageContentBody';
import { icons, kinds } from 'Helpers/Props';
import createAjaxRequest from 'Utilities/createAjaxRequest';
import DownloadSelectionModal from './DownloadSelectionModal';
import styles from './Songs.css';

const api = (url, options = {}) =>
  createAjaxRequest({ url, ...options }).request;
const message = (xhr, fallback) => xhr.responseJSON?.message || fallback;

function monitoringLabel(song) {
  if (!song.monitored) {
    return 'Not monitored';
  }
  return song.artistMonitored ? 'Monitored' : 'Automatic downloads paused';
}

function Songs() {
  const location = useLocation();
  const finding = location.pathname.endsWith('/songs/find');
  const libraryView =
    new URLSearchParams(location.search).get('view') === 'downloaded' ?
      'downloaded' :
      'all';
  const scope = location.pathname.endsWith('/songs/wanted') ?
    'wanted' :
    libraryView;
  const titleInput = useRef(null);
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
  const libraryTop = useRef(null);
  const [sort, setSort] = useState('title');
  const [refreshing, setRefreshing] = useState(false);
  const [downloadAlbum, setDownloadAlbum] = useState(null);
  const [deleteSong, setDeleteSong] = useState(null);

  useEffect(() => {
    if (finding) {
      titleInput.current?.focus();
    }
  }, [finding]);

  useEffect(() => {
    setPage(0);
  }, [scope, filter, sort]);

  useEffect(() => {
    let active = true;
    Promise.all([
      api('/rootfolder'),
      api('/qualityprofile'),
      api('/spotarr/song')
    ])
      .then(([folders, qualities, songs]) => {
        if (active) {
          setRoots(folders);
          setProfiles(qualities);
          setRootId(folders[0]?.id || 0);
          setProfileId(
            folders[0]?.defaultQualityProfileId || qualities[0]?.id || 0
          );
          setLibrary(songs);
          setLoading(false);
        }
      })
      .catch((xhr) => {
        if (active) {
          setError(
            message(
              xhr,
              'Unable to load your library settings. Reload to try again.'
            )
          );
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, []);

  async function search(
    offset = 0,
    nextQuery = { title, artist, albumReleasesOnly }
  ) {
    setSearching(true);
    setError(null);
    setResults(null);
    setQuery(nextQuery);
    try {
      setResults(
        await api('/spotarr/song/lookup', { data: { ...nextQuery, offset } })
      );
    } catch (xhr) {
      setError(
        message(xhr, 'Song search is unavailable. Please try again shortly.')
      );
    } finally {
      setSearching(false);
    }
  }

  async function add(song) {
    setBusy(song.recordingId);
    setError(null);
    setNotice(null);
    try {
      const added = await api('/spotarr/song', {
        method: 'POST',
        contentType: 'application/json',
        data: JSON.stringify({
          recordingId: song.recordingId,
          rootFolderId: rootId,
          qualityProfileId: profileId,
          searchForSong: searchOnAdd,
          albumReleasesOnly: query.albumReleasesOnly
        })
      });
      setLibrary(await api('/spotarr/song'));
      setNotice(
        `Added “${added.title}”. ${
          searchOnAdd ?
            'A download search is queued.' :
            'The song is now monitored.'
        }${
          added.artistMonitored ?
            '' :
            ' This artist is unmonitored, so automatic RSS downloads are paused.'
        }`
      );
    } catch (xhr) {
      setError(message(xhr, 'Unable to add this song. Please try again.'));
    } finally {
      setBusy(null);
    }
  }

  async function changeSong(song, action) {
    setBusy(song.recordingId || String(song.trackId));
    setError(null);
    setNotice(null);
    try {
      if (action === 'ignore') {
        await api(`/spotarr/song/${song.trackId}`, { method: 'DELETE' });
        setLibrary(await api('/spotarr/song'));
        setNotice(
          `Stopped monitoring “${song.title}”. Existing files are kept.`
        );
      } else {
        await api('/command', {
          method: 'POST',
          contentType: 'application/json',
          data: JSON.stringify({
            name: 'AlbumSearch',
            albumIds: [song.albumId]
          })
        });
        setNotice(
          `Download search queued for “${song.title}” and other selected songs in its release.`
        );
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
    setBusy(deleteSong.recordingId || String(deleteSong.trackId));
    setError(null);
    setNotice(null);
    try {
      await api(
        `/spotarr/song/${deleteSong.trackId}/file?trackFileId=${deleteSong.trackFileId}`,
        { method: 'DELETE' }
      );
      setNotice(
        `Deleted “${deleteSong.title}” from the shared music folder and stopped monitoring it in Spotarr.`
      );
      setDeleteSong(null);
      setLibrary(await api('/spotarr/song'));
    } catch (xhr) {
      setDeleteSong(null);
      setError(
        message(
          xhr,
          'Unable to delete this song. Refresh your songs before trying again.'
        )
      );
    } finally {
      setBusy(null);
    }
  }, [busy, deleteSong]);

  const cancelDelete = useCallback(() => {
    if (!busy) {
      setDeleteSong(null);
    }
  }, [busy]);

  const wanted = new Set(
    library
      .filter((song) => song.monitored || song.hasFile)
      .map((song) => song.recordingId)
  );
  const downloaded = library.filter((song) => song.hasFile).length;
  const pending = library.filter(
    (song) => song.monitored && !song.hasFile
  ).length;
  const filtered = library.filter((song) => {
    const matchesScope =
      scope === 'all' ||
      (scope === 'downloaded' && song.hasFile) ||
      (scope === 'wanted' && song.monitored && !song.hasFile);
    return (
      matchesScope &&
      `${song.title} ${song.artist}`
        .toLowerCase()
        .includes(filter.toLowerCase())
    );
  });
  filtered.sort(
    (a, b) =>
      a[sort].localeCompare(b[sort], undefined, {
        sensitivity: 'base',
        numeric: true
      }) ||
        a.title.localeCompare(b.title) ||
        a.trackId - b.trackId
  );
  const pageCount = Math.max(1, Math.ceil(filtered.length / 30));
  const currentPage = Math.min(page, pageCount - 1);

  const refreshLibrary = useCallback(async() => {
    setRefreshing(true);
    setError(null);
    try {
      setLibrary(await api('/spotarr/song'));
    } catch (xhr) {
      setError(message(xhr, 'Unable to refresh songs.'));
    } finally {
      setRefreshing(false);
    }
  }, []);

  const libraryTitle = scope === 'wanted' ? 'Wanted songs' : 'Your songs';
  const libraryHeading =
    scope === 'wanted' ? 'Worth waiting for.' : 'Your songs.';
  const libraryIntro =
    scope === 'wanted' ?
      'The songs you’ve chosen, ready to find and download.' :
      'The tracks you love, all in one place.';
  const emptyTitles = {
    wanted: 'All caught up.',
    downloaded: 'Your collection starts here.',
    all: 'Make room for your favourites.'
  };
  const emptyIntro =
    scope === 'wanted' ?
      'No songs are waiting to be downloaded.' :
      'Find a song and add it to start building your collection.';

  return (
    <PageContent title={finding ? 'Find songs' : libraryTitle}>
      <PageContentBody>
        <div className={styles.content}>
          <header className={styles.hero}>
            <div>
              <span className={styles.eyebrow}>
                {finding ? 'MAKE IT YOURS' : 'YOUR MUSIC COLLECTION'}
              </span>
              <h1>{finding ? 'Find your next song.' : libraryHeading}</h1>
              <p>
                {finding ?
                  'Pick the recording you love. We’ll take care of the rest.' :
                  libraryIntro}
              </p>
            </div>
            {finding ? (
              <Link className={styles.backLink} to="/songs">
                Back to your songs
              </Link>
            ) : (
              <Link className={styles.primaryLink} to="/songs/find">
                <Icon name={icons.ADD} /> Find songs
              </Link>
            )}
          </header>
          <div aria-live="polite">
            {error ? <Alert kind={kinds.DANGER}>{error}</Alert> : null}
            {notice ? <Alert kind={kinds.SUCCESS}>{notice}</Alert> : null}
          </div>
          {finding ? (
            <>
              <section className={styles.searchPanel} aria-label="Find songs">
                <form
                  className={styles.search}
                  onSubmit={(event) => {
                    event.preventDefault();
                    search();
                  }}
                >
                  <label className={styles.field}>
                    Song title
                    <input
                      id="spotarr-song-title"
                      ref={titleInput}
                      required={true}
                      minLength={2}
                      maxLength={200}
                      value={title}
                      placeholder="What song are you looking for?"
                      onChange={(event) => setTitle(event.target.value)}
                    />
                  </label>
                  <label className={styles.field}>
                    <span>
                      Artist <span className={styles.hint}>(optional)</span>
                    </span>
                    <input
                      maxLength={200}
                      value={artist}
                      placeholder="Narrow it down by artist"
                      onChange={(event) => setArtist(event.target.value)}
                    />
                  </label>
                  <button
                    className={styles.searchButton}
                    type="submit"
                    disabled={searching || title.trim().length < 2}
                  >
                    <Icon name={icons.SEARCH} />{' '}
                    {searching ? 'Searching…' : 'Search songs'}
                  </button>
                  <div className={styles.searchOptions}>
                    <label className={styles.check}>
                      <input
                        type="checkbox"
                        checked={albumReleasesOnly}
                        disabled={searching}
                        onChange={(event) =>
                          setAlbumReleasesOnly(event.target.checked)
                        }
                      />
                      Album releases only
                    </label>
                    <span className={styles.hint}>
                      Skip recordings tagged as live, remixes, or demos.
                    </span>
                  </div>
                </form>
                <details className={styles.options}>
                  <summary>
                    Song preferences{' '}
                    <span className={styles.hint}>
                      Folder, quality &amp; automatic search
                    </span>
                  </summary>
                  <div className={styles.preferences}>
                    <label className={styles.field}>
                      Library folder
                      <select
                        value={rootId}
                        disabled={loading || !!busy}
                        onChange={(event) => {
                          const id = Number(event.target.value);
                          setRootId(id);
                          setProfileId(
                            roots.find((r) => r.id === id)
                              .defaultQualityProfileId
                          );
                        }}
                      >
                        {roots.length ? null : (
                          <option value={0}>Set up a library folder</option>
                        )}
                        {roots.map((root) => (
                          <option key={root.id} value={root.id}>
                            {root.path}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className={styles.field}>
                      Default quality
                      <select
                        value={profileId}
                        disabled={loading || !!busy}
                        onChange={(event) =>
                          setProfileId(Number(event.target.value))
                        }
                      >
                        {profiles.map((profile) => (
                          <option key={profile.id} value={profile.id}>
                            {profile.name}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className={styles.check}>
                      <input
                        type="checkbox"
                        checked={searchOnAdd}
                        disabled={!!busy}
                        onChange={(event) =>
                          setSearchOnAdd(event.target.checked)
                        }
                      />
                      Search download sources after adding
                    </label>
                  </div>
                </details>
              </section>
              {!loading && !roots.length ? (
                <Alert kind={kinds.WARNING}>
                  Choose a music folder in{' '}
                  <Link to="/settings/mediamanagement">Media Management</Link>{' '}
                  before adding songs. You can search now.
                </Alert>
              ) : null}
              {searching ? <LoadingIndicator /> : null}
              {results && !searching ? (
                <section
                  className={styles.section}
                  aria-label="Song search results"
                >
                  <div className={styles.sectionHeading}>
                    <h2>Choose your recording</h2>
                    <span className={styles.hint}>
                      {results.totalRecords.toLocaleString()} results
                    </span>
                  </div>
                  <p className={styles.hint}>
                    {query.albumReleasesOnly ?
                      'Album releases only. Turn off the filter to explore other versions.' :
                      'All versions, including live performances, remixes, and edits.'}
                  </p>
                  {results.records.length === 0 ? (
                    <div className={styles.empty}>
                      <h3>No songs found</h3>
                      <p>
                        Try a shorter title, remove the artist, or turn off
                        Album releases only.
                      </p>
                    </div>
                  ) : null}
                  <ul className={styles.songList}>
                    {results.records.map((song) => (
                      <li className={styles.resultRow} key={song.recordingId}>
                        <span className={styles.trackMark} aria-hidden="true">
                          ♪
                        </span>
                        <div className={styles.song}>
                          <strong>{song.title}</strong>
                          <span>{song.artist}</span>
                          <span className={styles.hint}>
                            {[
                              song.disambiguation,
                              song.firstReleaseDate,
                              song.duration ?
                                `${Math.floor(
                                  song.duration / 60000
                                )}:${String(
                                  Math.floor(song.duration / 1000) % 60
                                ).padStart(2, '0')}` :
                                null,
                              song.releaseTitle
                            ]
                              .filter(Boolean)
                              .join(' · ')}
                          </span>
                        </div>
                        <SpinnerButton
                          kind={
                            wanted.has(song.recordingId) ?
                              kinds.DEFAULT :
                              kinds.PRIMARY
                          }
                          isDisabled={
                            !!busy ||
                            !rootId ||
                            !profileId ||
                            wanted.has(song.recordingId)
                          }
                          isSpinning={busy === song.recordingId}
                          onPress={() => add(song)}
                        >
                          {wanted.has(song.recordingId) ?
                            'In your songs' :
                            'Add song'}
                        </SpinnerButton>
                      </li>
                    ))}
                  </ul>
                  <div className={styles.paging}>
                    <Button
                      isDisabled={results.offset === 0}
                      onPress={() =>
                        search(Math.max(0, results.offset - 25), query)
                      }
                    >
                      Previous results
                    </Button>
                    <span className={styles.hint}>
                      Page {Math.floor(results.offset / 25) + 1}
                    </span>
                    <Button
                      isDisabled={
                        results.offset + 25 >= results.totalRecords ||
                        results.offset >= 1000
                      }
                      onPress={() => search(results.offset + 25, query)}
                    >
                      Next results
                    </Button>
                  </div>
                </section>
              ) : null}
              {!results && !searching ? (
                <div className={styles.discoveryEmpty}>
                  <span className={styles.largeNote} aria-hidden="true">
                    ♪
                  </span>
                  <h2>A favourite. A new discovery. Just one song.</h2>
                  <p>
                    Search by title to get started. Choose individual recordings
                    without adding an entire artist or album.
                  </p>
                  <span className={styles.hint}>
                    Music metadata from MusicBrainz
                  </span>
                </div>
              ) : null}
            </>
          ) : (
            <section ref={libraryTop} className={styles.section}
              aria-label="Your songs"
            >
              <nav className={styles.filters} aria-label="Song collections">
                <Link
                  className={
                    scope === 'all' ? styles.activeFilter : styles.filter
                  }
                  aria-current={scope === 'all' ? 'page' : undefined}
                  to="/songs"
                >
                  All songs{' '}
                  <span>{loading ? '—' : library.length.toLocaleString()}</span>
                </Link>
                <Link
                  className={
                    scope === 'downloaded' ? styles.activeFilter : styles.filter
                  }
                  aria-current={scope === 'downloaded' ? 'page' : undefined}
                  to="/songs?view=downloaded"
                >
                  Downloaded{' '}
                  <span>{loading ? '—' : downloaded.toLocaleString()}</span>
                </Link>
                <Link
                  className={
                    scope === 'wanted' ? styles.activeFilter : styles.filter
                  }
                  aria-current={scope === 'wanted' ? 'page' : undefined}
                  to="/songs/wanted"
                >
                  Wanted <span>{loading ? '—' : pending.toLocaleString()}</span>
                </Link>
              </nav>
              <div className={styles.libraryToolbar}>
                <label className={styles.librarySearch}>
                  <Icon name={icons.SEARCH} />
                  <input
                    aria-label="Filter your songs"
                    value={filter}
                    placeholder="Filter by song or artist"
                    onChange={(event) => setFilter(event.target.value)}
                  />
                </label>
                <label className={styles.sort}>
                  Sort by
                  <select
                    value={sort}
                    onChange={(event) => setSort(event.target.value)}
                  >
                    <option value="title">Song title</option>
                    <option value="artist">Artist</option>
                  </select>
                </label>
                <SpinnerButton
                  isDisabled={loading || !!busy || refreshing}
                  isSpinning={refreshing}
                  onPress={refreshLibrary}
                >
                  Refresh
                </SpinnerButton>
              </div>
              {loading ? <LoadingIndicator /> : null}
              {!loading && !filtered.length ? (
                <div className={styles.empty}>
                  <span className={styles.largeNote} aria-hidden="true">
                    ♪
                  </span>
                  <h2>{filter ? 'No matching songs' : emptyTitles[scope]}</h2>
                  <p>
                    {filter ?
                      'Try another title or artist, or clear your filter.' :
                      emptyIntro}
                  </p>
                  {filter ? (
                    <Button onPress={() => setFilter('')}>Clear filter</Button>
                  ) : (
                    <Link className={styles.primaryLink} to="/songs/find">
                      Find songs
                    </Link>
                  )}
                </div>
              ) : null}
              {filtered.length ? (
                <>
                  <div className={styles.columnHead} aria-hidden="true">
                    <span>SONG / ARTIST</span>
                    <span>STATUS</span>
                    <span>ACTIONS</span>
                  </div>
                  <ul className={styles.songList}>
                    {filtered
                      .slice(currentPage * 30, (currentPage + 1) * 30)
                      .map((song) => (
                        <li className={styles.row} key={song.trackId}>
                          <div className={styles.track}>
                            <span
                              className={styles.trackMark}
                              aria-hidden="true"
                            >
                              ♪
                            </span>
                            <div className={styles.song}>
                              <strong>{song.title}</strong>
                              <span>{song.artist}</span>
                              <span className={styles.release}>
                                {song.albumTitle}
                              </span>
                            </div>
                          </div>
                          <div className={styles.status}>
                            <span
                              className={
                                song.hasFile ? styles.downloaded : styles.wanted
                              }
                            >
                              <Icon
                                name={
                                  song.hasFile ? icons.CHECK : icons.DOWNLOADING
                                }
                              />{' '}
                              {song.hasFile ? 'Downloaded' : 'Wanted'}
                            </span>
                            <span className={styles.hint}>
                              {monitoringLabel(song)}
                            </span>
                          </div>
                          <div className={styles.actions}>
                            {song.monitored && !song.hasFile ? (
                              <Button
                                isDisabled={!!busy}
                                onPress={() => changeSong(song, 'search')}
                              >
                                Find download
                              </Button>
                            ) : null}
                            {song.hasFile ? (
                              <button
                                className={styles.deleteButton}
                                disabled={!!busy}
                                onClick={() => setDeleteSong(song)}
                              >
                                Delete file
                              </button>
                            ) : null}
                            <details className={styles.more}>
                              <summary
                                aria-label={`More actions for ${song.title}`}
                              >
                                •••
                              </summary>
                              <div className={styles.moreMenu}>
                                {song.monitored ? (
                                  <Button
                                    isDisabled={!!busy}
                                    onPress={() => changeSong(song, 'ignore')}
                                  >
                                    Stop monitoring
                                  </Button>
                                ) : null}
                                {song.monitored ? (
                                  <Button
                                    isDisabled={!!busy}
                                    onPress={() =>
                                      setDownloadAlbum(song.albumId)
                                    }
                                  >
                                    Choose download files
                                  </Button>
                                ) : null}
                                {song.monitored && song.hasFile ? (
                                  <Button
                                    isDisabled={!!busy}
                                    onPress={() => changeSong(song, 'search')}
                                  >
                                    Find upgrade
                                  </Button>
                                ) : null}
                                <Link to={`/album/${song.albumForeignId}`}>
                                  Release details
                                </Link>
                              </div>
                            </details>
                          </div>
                        </li>
                      ))}
                  </ul>
                  <div className={styles.libraryFooter}>
                    <span className={styles.hint}>
                      {currentPage * 30 + 1}–
                      {Math.min((currentPage + 1) * 30, filtered.length)} of{' '}
                      {filtered.length.toLocaleString()} songs
                    </span>
                    {pageCount > 1 ? (
                      <div className={styles.paging}>
                        <Button
                          isDisabled={currentPage === 0}
                          onPress={() => {
                            setPage(currentPage - 1);
                            libraryTop.current?.scrollIntoView({ block: 'start' });
                          }}
                        >
                          Previous
                        </Button>
                        <span>
                          {currentPage + 1} / {pageCount}
                        </span>
                        <Button
                          isDisabled={currentPage + 1 >= pageCount}
                          onPress={() => {
                            setPage(currentPage + 1);
                            libraryTop.current?.scrollIntoView({ block: 'start' });
                          }}
                        >
                          Next
                        </Button>
                      </div>
                    ) : null}
                  </div>
                </>
              ) : null}
              <p className={styles.libraryNote}>
                Your shared music library. Deleting a file also removes it from
                Lidarr and Plex.
              </p>
            </section>
          )}
        </div>
        {downloadAlbum ? (
          <DownloadSelectionModal
            albumId={downloadAlbum}
            isOpen={true}
            onModalClose={() => setDownloadAlbum(null)}
          />
        ) : null}
        {deleteSong ? (
          <ConfirmModal
            isOpen={true}
            kind={kinds.DANGER}
            title="Delete song file?"
            confirmLabel="Delete file"
            isSpinning={!!busy}
            message={
              <div>
                <p>
                  Delete “{deleteSong.title}” by {deleteSong.artist}?
                </p>
                <p>
                  This removes the shared file used by Spotarr, Lidarr, and
                  Plex. Your configured recycle bin will be used if enabled.
                </p>
                <p>
                  Spotarr will stop monitoring this song. Lidarr has separate
                  monitoring settings and may download it again.
                </p>
                <p className={styles.filePath}>{deleteSong.path}</p>
              </div>
            }
            onConfirm={deleteFile}
            onCancel={cancelDelete}
          />
        ) : null}
      </PageContentBody>
    </PageContent>
  );
}

export default Songs;
