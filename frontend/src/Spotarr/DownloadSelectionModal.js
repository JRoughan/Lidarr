import PropTypes from 'prop-types';
import React, { useEffect, useState } from 'react';
import Alert from 'Components/Alert';
import Button from 'Components/Link/Button';
import SpinnerButton from 'Components/Link/SpinnerButton';
import LoadingIndicator from 'Components/Loading/LoadingIndicator';
import Modal from 'Components/Modal/Modal';
import ModalBody from 'Components/Modal/ModalBody';
import ModalContent from 'Components/Modal/ModalContent';
import ModalFooter from 'Components/Modal/ModalFooter';
import ModalHeader from 'Components/Modal/ModalHeader';
import { kinds, sizes } from 'Helpers/Props';
import createAjaxRequest from 'Utilities/createAjaxRequest';
import formatBytes from 'Utilities/Number/formatBytes';
import styles from './SongSelectionModal.css';

function DownloadSelectionModal({ albumId, isOpen, onModalClose }) {
  const [downloads, setDownloads] = useState([]);
  const [download, setDownload] = useState(null);
  const [files, setFiles] = useState([]);
  const [selection, setSelection] = useState({});
  const [fullAlbum, setFullAlbum] = useState(false);
  const [loading, setLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState(null);

  useEffect(() => {
    if (!isOpen) {
      return undefined;
    }
    setDownload(null);
    setError(null);
    setLoading(true);
    const { request, abortRequest } = createAjaxRequest({ url: '/spotarr/download', data: { albumId } });
    request.then((items) => {
      setDownloads(items);
      setLoading(false);
    }, (xhr) => {
      if (!xhr.aborted) {
        setError('Unable to load downloads.');
        setLoading(false);
      }
    });
    return abortRequest;
  }, [albumId, isOpen]);

  async function load(item) {
    setLoading(true);
    setError(null);
    try {
      const result = await createAjaxRequest({ url: `/spotarr/download/${item.clientId}/${item.downloadId}` }).request;
      setDownload(result.download);
      setFiles(result.files);
      setSelection(Object.fromEntries(result.download.files.map((f) => [f.index, `${f.albumId}|${f.songKey}`])));
      setFullAlbum(result.download.fullAlbum);
    } catch (xhr) {
      setError(xhr.responseJSON?.message || 'Unable to read torrent files. Check qBittorrent and try again.');
    } finally {
      setLoading(false);
    }
  }

  async function save() {
    setSaving(true);
    setError(null);
    const selectedFiles = fullAlbum ? [] : files.filter((f) => selection[f.index]).map((f) => {
      const song = download.songs.find((s) => `${s.albumId}|${s.key}` === selection[f.index]);
      return { index: f.index, name: f.name, songKey: song.key, albumId: song.albumId };
    });
    try {
      await createAjaxRequest({ url: `/spotarr/download/${download.clientId}/${download.downloadId}`, method: 'PUT',
        contentType: 'application/json', data: JSON.stringify({ files: selectedFiles, fullAlbum }) }).request;
      onModalClose();
    } catch (xhr) {
      setError(xhr.responseJSON?.message || 'Unable to apply file selections.');
    } finally {
      setSaving(false);
    }
  }

  return (
    <Modal isOpen={isOpen} size={sizes.LARGE}
      onModalClose={onModalClose}
    >
      <ModalContent onModalClose={onModalClose}>
        <ModalHeader>Download files</ModalHeader>
        <ModalBody>
          {error ? <Alert kind={kinds.DANGER}>{error}</Alert> : null}
          {loading ? <LoadingIndicator /> : null}
          {!download && !loading ? <div>
            <p>Choose a Spotarr download to review which files qBittorrent downloads.</p>
            {downloads.length === 0 ? <p>No selective downloads yet. Choose songs, then search for a release.</p> : null}
            {downloads.map((item) => (<div key={`${item.clientId}-${item.downloadId}`} className={styles.file}>
              <span>{item.title}<br />{item.message || item.state}</span>
              <Button isDisabled={item.state === 'imported'} onPress={() => load(item)}>{item.state === 'imported' ? 'Imported' : 'Choose files'}</Button>
            </div>))}
          </div> : null}
          {download && !loading ? <div>
            <p><strong>{download.title}</strong></p>
            <p>Assign one audio file to each wanted song. All other files are set to “Do not download” in qBittorrent.</p>
            <label className={styles.song}>
              <input type="checkbox" checked={fullAlbum}
                disabled={saving} onChange={(event) => setFullAlbum(event.target.checked)}
              />
              Download the entire release and import only wanted songs
            </label>
            {files.length === 0 ? <p>Waiting for torrent metadata. Use Refresh files when qBittorrent has found peers.</p> : null}
            {files.map((file) => (<div key={file.index} className={styles.file}>
              <span>{file.name}<br />{formatBytes(file.size)} · {Math.round(file.progress * 100)}%</span>
              <select aria-label={`Song for ${file.name}`} className={styles.select}
                value={selection[file.index] || ''}
                disabled={fullAlbum || saving || !(/\.(mp3|flac|m4a|ogg|opus|wav|aiff?|ape|wv|alac)$/i).test(file.name)}
                onChange={(event) => setSelection({ ...selection, [file.index]: event.target.value })}
              >
                <option value="">Ignore</option>
                {download.songs.map((song) => <option key={`${song.albumId}|${song.key}`} value={`${song.albumId}|${song.key}`}>{song.title}</option>)}
              </select>
            </div>))}
          </div> : null}
        </ModalBody>
        <ModalFooter>
          {download ? <Button isDisabled={saving || loading} onPress={() => load(download)}>Refresh files</Button> : null}
          <Button isDisabled={saving} onPress={onModalClose}>Close</Button>
          {download ? (
            <SpinnerButton
              kind={kinds.PRIMARY}
              isSpinning={saving}
              isDisabled={saving || loading || !files.length || download.state === 'imported'}
              onPress={() => save()}
            >
              Apply and download
            </SpinnerButton>
          ) : null}
        </ModalFooter>
      </ModalContent>
    </Modal>
  );
}

DownloadSelectionModal.propTypes = {
  albumId: PropTypes.number.isRequired,
  isOpen: PropTypes.bool.isRequired,
  onModalClose: PropTypes.func.isRequired
};

export default DownloadSelectionModal;
