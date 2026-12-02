let capture;
let referenceContext;
let reference;

export function captureAvailable() {
    return window.isSecureContext && !!navigator.mediaDevices?.getUserMedia
        && typeof AudioWorkletNode === "function";
}

export async function startCapture() {
    let context;
    let stream;
    try {
        context = new AudioContext({ latencyHint: "interactive" });
        const resumed = context.resume();
        resumed.catch(() => {});
        stream = await navigator.mediaDevices.getUserMedia({
            audio: { channelCount: 1, autoGainControl: false, echoCancellation: false, noiseSuppression: false }
        });
        await resumed;
        await context.audioWorklet.addModule(new URL("./capture-worklet.js", import.meta.url));
        const source = context.createMediaStreamSource(stream);
        const worklet = new AudioWorkletNode(context, "noteriff-capture");
        const packets = [];
        worklet.port.onmessage = event => {
            if (packets.length === 8)
                packets.shift();
            packets.push(event.data);
        };
        // The worklet emits silence to the output. The connection keeps capture running.
        source.connect(worklet).connect(context.destination);
        capture = { context, stream, worklet, packets };
        return context.sampleRate;
    } catch {
        stream?.getTracks().forEach(track => track.stop());
        if (context)
            void context.close();
        return 0;
    }
}

export function captureAlive() {
    return !!capture?.stream.getAudioTracks().some(track => track.readyState === "live");
}

export function readCapture() {
    return capture?.packets.splice(0).flatMap(packet => Array.from(packet)) ?? [];
}

export function stopCapture() {
    if (!capture)
        return;
    capture.worklet.port.close();
    capture.worklet.disconnect();
    capture.stream.getTracks().forEach(track => track.stop());
    void capture.context.close();
    capture = undefined;
}

export function unlockReferenceAudio(event) {
    if (!event.isTrusted)
        return;
    try {
        const context = referenceContext ??= new AudioContext();
        if (context.state !== "running")
            void context.resume().catch(() => {});
    } catch (error) {
        console.warn("Could not unlock reference audio.", error);
    }
}

export async function startSampleReference() {
    stopReference();
    const context = referenceContext ??= new AudioContext();
    const output = context.createGain();
    output.connect(context.destination);
    const audioSession = capture ? undefined : navigator.audioSession;
    reference = { context, output, audioSession, previousAudioType: audioSession?.type,
        start: 0, queuedSeconds: 0, next: 0, sources: new Set() };
    // Explicit listening uses the media output on Safari, including in Silent Mode.
    if (audioSession)
        audioSession.type = "playback";
    if (context.state !== "running")
        await context.resume();
    return context.sampleRate;
}

export function soundFontUrl() {
    return new URL("./GeneralUser-GS.sf2", import.meta.url).href;
}

export function queueReference(pcm) {
    const playback = reference;
    const { context } = playback;
    const buffer = context.createBuffer(1, pcm.length / Float32Array.BYTES_PER_ELEMENT, context.sampleRate);
    const channel = buffer.getChannelData(0);
    pcm.copyTo(new Uint8Array(channel.buffer, channel.byteOffset, channel.byteLength));
    if (playback.next <= context.currentTime) {
        playback.next = context.currentTime + 0.06;
        playback.start = playback.next - playback.queuedSeconds;
    }
    const source = context.createBufferSource();
    source.buffer = buffer;
    source.connect(playback.output);
    playback.sources.add(source);
    source.onended = () => {
        source.disconnect();
        playback.sources.delete(source);
    };
    source.start(playback.next);
    playback.next += buffer.duration;
    playback.queuedSeconds += buffer.duration;
}

export function referenceBufferedSeconds() {
    return reference ? Math.max(0, reference.next - reference.context.currentTime) : 0;
}

export function referencePosition() {
    return reference ? Math.min(reference.queuedSeconds, Math.max(0, reference.context.currentTime - reference.start)) : 0;
}

export function stopReference() {
    if (!reference)
        return;
    reference.output.disconnect();
    for (const source of reference.sources)
        source.stop();
    if (reference.audioSession)
        reference.audioSession.type = reference.previousAudioType;
    reference = undefined;
}
