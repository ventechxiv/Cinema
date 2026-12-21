# Draft issue for livekit/rust-sdks

**Title:** Published audio tracks are never marked stereo, so the server never negotiates `stereo=1`

---

### Summary

Publishing a stereo `AudioSource` (48 kHz, 2 channels) works, but listeners always get mono. The SFU
only adds `stereo=1` to the Opus fmtp in its answer to the publisher when the track's `AudioTrackInfo`
lists `TF_STEREO`, and the Rust SDK never sends that feature (nor the deprecated `stereo` flag) in
`AddTrackRequest`. `TrackPublishOptions` has no way to ask for it, so no client built on the Rust core
(including the FFI-based SDKs such as the .NET one) can publish stereo audio.

### Environment

- livekit-server v1.13.11, self-hosted, single node
- Livekit.Rtc.Dotnet 0.1.9 (Rust core through FFI; client protocol 18), Windows 11
- Same result with `RoomOptions.SinglePeerConnection` on and off

### Steps to reproduce

1. Create an `AudioSource(48000, 2)` and publish its track with `dtx: false`, `red: false`, and
   `audio_encoding.max_bitrate` set to 256 kbps.
2. Subscribe from a second participant and read the PCM from an `AudioStream` at 48 kHz, 2 channels.
3. Send a 1 kHz tone on the left channel only, with silence on the right.

### Expected

The left channel carries the tone and the right channel is silent.

### Actual

Both channels carry the tone at the same level, 6 dB below what was sent: the signal was downmixed to
mono. Measured over 6 s: L −21.1 dBFS, R −21.1 dBFS. A centred tone at the same amplitude arrives at the
sent level (−15.05 dBFS in, −15.05 dBFS out), so only the stereo image is lost.

Negotiated codec, from `GetStats` on each side:

- Publisher (outbound): `audio/opus 48000 Hz, 2 channels, fmtp "minptime=10;useinbandfec=1"`. No `stereo=1`.
- Subscriber (inbound): `audio/opus 48000 Hz, 2 channels, fmtp "minptime=10;stereo=1;useinbandfec=1"`.

The server log records the published track with only `"audioFeatures": ["TF_NO_DTX"]` (from
`disable_dtx`). With `SinglePeerConnection` on, the server logs `"SinglePeerConnection": true` and the
result is the same.

### Cause

- **Server** (`livekit/livekit`, `pkg/rtc/participant_sdp.go`, `configurePublisherAnswer` →
  `rewriteOpusFmtp`): when writing the answer to the publisher's offer, it drops any `stereo=` in the
  Opus fmtp and adds `stereo=1;maxaveragebitrate=510000` only if the track's `AudioFeatures` contain
  `TF_STEREO`.
- **Rust SDK** (`livekit/src/room/participant/local_participant.rs`, `prepare_publish`): builds
  `AddTrackRequest` with `disable_dtx: !options.dtx` and pushes only `TfPreconnectBuffer` into
  `audio_features`. It never sets `TfStereo` or the deprecated `stereo` field.
- **Options** (`livekit/src/room/options.rs`, `TrackPublishOptions`): there is no stereo field. The FFI
  protocol's `TrackPublishOptions` has none either (it has `audio_encoding.max_bitrate`, `dtx`, `red`,
  `source`, `stream`, `preconnect_buffer`, among others), so the FFI SDKs can't ask for it.
- `munge_stereo_for_audio` in `rtc_engine/peer_transport.rs` adds `stereo=1` to the client's offer in
  single-PC mode, but that only affects what the client is willing to receive. The publisher's encoder
  follows the server's answer, which strips it again.

### What the protocol already offers

From `livekit/protocol`:

- `livekit_rtc.proto`, `message AddTrackRequest`:
  - `repeated AudioTrackFeature audio_features = 17;`
  - `bool stereo = 12 [deprecated = true]; // deprecated in favor of audio_features`
  - `bool disable_dtx = 7 [deprecated = true];`
- `livekit_models.proto`, `enum AudioTrackFeature`: `TF_STEREO = 0`, `TF_NO_DTX = 1`,
  `TF_AUTO_GAIN_CONTROL = 2`, `TF_ECHO_CANCELLATION = 3`, `TF_NOISE_SUPPRESSION = 4`,
  `TF_ENHANCED_NOISE_CANCELLATION = 5`, `TF_PRECONNECT_BUFFER = 6`.

The FFI protocol already exposes the same enum (`AudioTrackFeature` with `TF_STEREO`) on the read side,
in `TrackPublicationInfo.audio_features`, but there is no way to set it when publishing.

### Suggested fix

Add a `stereo: bool` to `TrackPublishOptions` (and the FFI `TrackPublishOptions`), and in
`prepare_publish` push `AudioTrackFeature::TfStereo` into `audio_features` when it is set. Setting it
by default when the source has two channels would also work. Optionally also push `TfNoDtx` there
instead of relying on the deprecated `disable_dtx`.

This would let music and screen-share audio keep their stereo image. No server change is needed: the
server already honours `TF_STEREO`.
