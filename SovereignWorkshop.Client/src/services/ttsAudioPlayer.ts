class TtsAudioPlayer {
    audioContext: AudioContext | null = null;
    analyser: AnalyserNode | null = null;
    gainNode: GainNode | null = null;
    currentSource: AudioBufferSourceNode | null = null;
    queue: Array<{ base64: string; sampleRate: number }> = [];
    playing = false;
    onAmplitude: ((value: number) => void) | null = null;

    init() {
        if (this.audioContext) return;
        this.audioContext = new AudioContext();
        this.analyser = this.audioContext.createAnalyser();
        this.analyser.fftSize = 256;
        this.gainNode = this.audioContext.createGain();
        this.gainNode.connect(this.analyser);
        this.analyser.connect(this.audioContext.destination);
    }

    async play(base64: string, sampleRate: number) {
        this.init();
        if (!this.audioContext || !this.analyser || !this.gainNode) return;

        if (this.audioContext.state === 'suspended') {
            await this.audioContext.resume();
        }

        const binaryStr = atob(base64);
        const bytes = new Uint8Array(binaryStr.length);
        for (let i = 0; i < binaryStr.length; i++) {
            bytes[i] = binaryStr.charCodeAt(i);
        }

        const float32 = new Float32Array(bytes.length / 4);
        const dv = new DataView(bytes.buffer);
        for (let i = 0; i < float32.length; i++) {
            float32[i] = dv.getFloat32(i * 4, true);
        }

        // --- NEW INT16 TO FLOAT32 CONVERTER ---
        // const int16SampleCount = bytes.length / 2; // Int16 uses 2 bytes per sample
        // const float32 = new Float32Array(int16SampleCount);
        // const dv = new DataView(bytes.buffer);
        //
        // for (let i = 0; i < float32.length; i++) {
        //     // Read 16-bit signed integer (little-endian) and normalize to [-1.0, 1.0]
        //     float32[i] = dv.getInt16(i * 2, true) / 32768.0;
        // }

        const buffer = this.audioContext.createBuffer(1, float32.length, sampleRate);
        buffer.getChannelData(0).set(float32);

        this.queue.push({ base64, sampleRate });
        if (!this.playing) {
            this.playNext();
        }
    }

    playNext() {
        if (this.queue.length === 0) {
            this.playing = false;
            return;
        }

        this.playing = true;
        const { base64, sampleRate } = this.queue.shift()!;

        const binaryStr = atob(base64);
        const bytes = new Uint8Array(binaryStr.length);
        for (let i = 0; i < binaryStr.length; i++) {
            bytes[i] = binaryStr.charCodeAt(i);
        }

        const float32 = new Float32Array(bytes.length / 4);
        const dv = new DataView(bytes.buffer);
        for (let i = 0; i < float32.length; i++) {
            float32[i] = dv.getFloat32(i * 4, true);
        }

        if (!this.audioContext || !this.gainNode) return;

        const buffer = this.audioContext.createBuffer(1, float32.length, sampleRate);
        buffer.getChannelData(0).set(float32);

        const source = this.audioContext.createBufferSource();
        source.buffer = buffer;
        source.connect(this.gainNode);
        this.currentSource = source;
        source.onended = () => {
            this.currentSource = null;
            this.playNext();
        };
        source.start();
    }

    getAmplitude(): number {
        if (!this.analyser) return 0;
        const data = new Uint8Array(this.analyser.frequencyBinCount);
        this.analyser.getByteFrequencyData(data);
        let sum = 0;
        for (let i = 0; i < data.length; i++) {
            sum += data[i];
        }
        return sum / data.length / 255;
    }

    stop() {
        if (this.currentSource) {
            try { this.currentSource.stop(); } catch { /* already stopped */ }
            this.currentSource = null;
        }
        this.queue = [];
        this.playing = false;
    }
}

export const ttsAudioPlayer = new TtsAudioPlayer();
