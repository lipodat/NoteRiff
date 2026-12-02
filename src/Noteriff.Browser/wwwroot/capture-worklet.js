class NoteriffCapture extends AudioWorkletProcessor {
    buffer = new Float32Array(512);
    offset = 0;

    process(inputs) {
        const samples = inputs[0]?.[0];
        for (let index = 0; samples && index < samples.length;) {
            const count = Math.min(samples.length - index, this.buffer.length - this.offset);
            this.buffer.set(samples.subarray(index, index + count), this.offset);
            index += count;
            this.offset += count;
            if (this.offset === this.buffer.length) {
                this.port.postMessage(this.buffer, [this.buffer.buffer]);
                this.buffer = new Float32Array(512);
                this.offset = 0;
            }
        }
        return true;
    }
}

registerProcessor("noteriff-capture", NoteriffCapture);
