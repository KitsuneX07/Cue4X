# Audio

Read this before previewing or exporting SoundWave objects, standalone audio tracks, or CRI, FMOD and Wwise audio banks. For a multi-format SoundWave, copy an exact `audioFormats` key. Read the CLI help and `cue4x schema` for format names and options.

## SoundWave and standalone tracks

For an inline or streamed PCM16 SoundWave use its inspected object ID. For multiple encodings, inspect the SoundWave object and copy one full key from `audioFormats`. For example, run `cue4x preview "$wave" --audio-format PCM_Main --duration-ms 25` and pass the same key to audio or WAV export. Ask which encoding to use if the choice is unclear.

For a standalone audio track use the file ID from a file search. Check for mono or stereo PCM16 or Vorbis support. For a short sample, run `cue4x preview "$track" --duration-ms 1000` with one returned ID. Check the ID, sample rate, channels, frame count and actual duration. Short clips end early. Read the temporary WAV at the returned path promptly and avoid starting playback. For a permanent export, choose `audio` to preserve the payload in an `.audio` file or `wav` for PCM16 playback. Report unsupported codecs or damaged inputs.

## CRI AFS2 and ACB

For CRI AFS2 or ACB, run `cue4x search Voices.awb --kind file`, set `bank` to the returned file ID, then run `cue4x inspect "$bank"` and `cue4x export "$bank" --format media --output tracks`. Match duplicate wave IDs by directory index. For `Memory.acb`, use the same workflow.

- An `acb/adx` offset is relative to the ACB for embedded `AwbFile`, or to the mounted sibling AWB identified by `owner` for a single StreamAwbAfs2Header matching its complete AFS2 directory in the same folder with the same stem.
- Mixed banks and nested stream tables are unsupported.
- Each `awb/adx` artifact preserves the ADX header and footer and excludes inter-track padding.

## FMOD

For plaintext FMOD, run `cue4x search Pulse.fsb --kind file` or `cue4x search Pair.bank --kind file`. Use the returned file ID in `cue4x inspect "$bank"` to capture rate and channels, then `cue4x export "$bank" --format media --output ./clips`. Match owner and index.

Each `.pcm` contains headerless PCM16. PCM8 and PCM32 yield unsigned 8-bit and signed 32-bit WAV respectively. Full GCADPCM (1, 2, 6 or 8 channels) blocks with DSP coefficients and full IMA ADPCM and FADPCM blocks yield PCM16 WAV. For `fsb/mpeg`, use media export for MP3. For `fsb/vorbis`, use media export for Ogg Vorbis with a known setup CRC. Match source offsets using inspect and use the artifact size for the decoded file. Use raw for the original bank and wav for supported single tracks.

## Wwise BNK and PCK

For standalone Wwise BNK/PCK, run `cue4x search Toolbox.bnk --kind file`, then `cue4x inspect "$bank" --limit 1` and page with the cursor. After confirmation, use `cue4x export "$bank" --format media --media-index "$index" --output ./clips` with the exact file ID and original inspect `value.index`. Omission exports every media row. Verify one artifact, owner, index, mediaId, offset and bytes even when IDs repeat.

- For a `crossBank` link, repeat `cue4x inspect "$bank" --cross-bank` on every page to scan mounted BNK/PCK files. Treat a direct Play bank ID, Sound and media match in either version as a candidate only.
- Inspect `targetFileId` and `bankOffset`, confirm the target row and pass its `targetFileId` and original index together, or use the stream `fileId`, and report incomplete scans (`complete=false`).
- For v140 and v172 read each event's `value.association`. Follow links by `actionId`, `soundId` and `mediaId`. Check `singleEventSingleSound` for a unique Sound after a missing action. Report `soundId` and `mediaId` even if `missingMedia` indicates a missing file. Report `singleEventSingleMedia` as a heuristic alongside the failed link.
- Check `complete` and `status` before citing a unique match. Reuse the bank row index for embedded bytes or `fileId` for a mounted stream. Keep prefetch fragments separate, list ambiguous candidates and report unresolved links. A display title alone cannot identify an event. A `.wem` may be a partial stream. Use raw to preserve the full bank.

## Optional audio tools

- Try the requested WAV export or preview first. Check individual batch codes. Only for `vgmstream_missing`, check for a trusted offline `vgmstream-cli.exe` (absolute `CUE4X_VGMSTREAM` with sibling DLLs). Explain that converting this track requires vgmstream, that the CLI would download the official Windows x64 r2168 ZIP from https://github.com/vgmstream/vgmstream/releases/download/r2168/vgmstream-win64.zip, verify SHA-256 and store the executable and DLLs in the user's local Cue4X tools folder for future conversions. Ask for explicit approval for this installation.
- Only after an explicit yes for this request run `cue4x install-vgmstream --consent`. On success report whether the managed decoder was newly installed (`status: installed`) or already present (`status: reused`, no download). Keep the local `path` private. Retry only the affected operation and use its result to assess track support. Development authorization, silence or refusal gives no consent. In those cases skip installation, stop offering dependent WAV exports and previews for this session, explain which tracks are affected, and do not ask again, fetch separately or substitute another tool. Original payloads, raw files and built-in conversions remain available on request.
- For `radadec_missing` use only a user-supplied trusted absolute `CUE4X_RADADEC` pointing to `radadec.exe`. Never acquire it. Restart an existing daemon after environment changes. Report decode errors and timeouts directly.
