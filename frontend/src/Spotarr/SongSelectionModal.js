import PropTypes from 'prop-types';
import React, { useEffect, useState } from 'react';
import { useDispatch } from 'react-redux';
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
import { fetchTracks } from 'Store/Actions/trackActions';
import createAjaxRequest from 'Utilities/createAjaxRequest';
import styles from './SongSelectionModal.css';

function SongSelectionModal({ albumId, isOpen, onModalClose }) {
  const dispatch = useDispatch();
  const [tracks, setTracks] = useState([]);
  const [selected, setSelected] = useState([]);
  const [loading, setLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState(null);

  useEffect(() => {
    if (!isOpen) {
      return undefined;
    }
    setLoading(true);
    setError(null);
    const { request, abortRequest } = createAjaxRequest({ url: '/track', data: { albumId } });
    request.then((items) => {
      setTracks(items);
      setSelected(items.filter((t) => t.monitored !== false).map((t) => t.id));
      setLoading(false);
    }, (xhr) => {
      if (!xhr.aborted) {
        setError('Unable to load songs. Close this window and try again.');
        setLoading(false);
      }
    });
    return abortRequest;
  }, [albumId, isOpen]);

  async function save(wholeAlbum = false) {
    setSaving(true);
    setError(null);
    try {
      await createAjaxRequest({ url: '/track/selection', method: 'PUT', contentType: 'application/json',
        data: JSON.stringify({ albumId, trackIds: selected, wholeAlbum }) }).request;
      dispatch(fetchTracks({ albumId }));
      onModalClose();
    } catch (xhr) {
      setError(xhr.responseJSON?.message || 'Unable to save song selections.');
    } finally {
      setSaving(false);
    }
  }

  return (
    <Modal isOpen={isOpen} size={sizes.LARGE}
      onModalClose={saving ? undefined : onModalClose}
    >
      <ModalContent onModalClose={onModalClose}>
        <ModalHeader>Choose songs</ModalHeader>
        <ModalBody>
          <p>Download and import the songs you select. Other tracks in the release are ignored. Files already in your library are kept.</p>
          <p>Save your choices before searching for a release. Keep the artist monitored to find new releases automatically.</p>
          {error ? <Alert kind={kinds.DANGER}>{error}</Alert> : null}
          {loading ? <LoadingIndicator /> : (
            <div>
              <div className={styles.toolbar}>
                <Button onPress={() => setSelected(tracks.map((t) => t.id))}>Select all</Button>
                <Button onPress={() => setSelected([])}>Clear all</Button>
                <span>{selected.length} of {tracks.length} selected</span>
              </div>
              {tracks.length === 0 ? <p>No tracks are available yet. Refresh the album metadata first.</p> : null}
              {tracks.map((track) => (
                <label key={track.id} className={styles.song}>
                  <input type="checkbox" checked={selected.includes(track.id)}
                    disabled={saving}
                    onChange={(event) => setSelected(event.target.checked ? [...selected, track.id] : selected.filter((id) => id !== track.id))}
                  />
                  <span className={styles.number}>{track.mediumNumber}.{track.trackNumber}</span>
                  <span className={styles.title}>{track.title}</span>
                  <span>{track.hasFile ? 'In library' : null}{!track.hasFile && (selected.includes(track.id) ? 'Wanted' : 'Ignored')}</span>
                </label>
              ))}
            </div>
          )}
        </ModalBody>
        <ModalFooter>
          <Button isDisabled={saving || loading || !tracks.length} onPress={() => save(true)}>Monitor whole album</Button>
          <Button isDisabled={saving} onPress={onModalClose}>Cancel</Button>
          <SpinnerButton kind={kinds.PRIMARY} isSpinning={saving}
            isDisabled={loading || saving || !tracks.length} onPress={() => save()}
          >Save selected songs</SpinnerButton>
        </ModalFooter>
      </ModalContent>
    </Modal>
  );
}

SongSelectionModal.propTypes = {
  albumId: PropTypes.number.isRequired,
  isOpen: PropTypes.bool.isRequired,
  onModalClose: PropTypes.func.isRequired
};

export default SongSelectionModal;
