import { useEffect, useRef, useState } from 'react';
import { Live2DModel } from 'react-live2d';
import { ttsAudioPlayer } from '../services/ttsAudioPlayer';

const CUBISM_CORE_URL = 'https://cubism.live2d.com/sdk-web/cubismcore/live2dcubismcore.min.js';
const MODEL_PATH = '/live2d/models/hiyori/hiyori.model3.json';

export default function Live2DAvatar() {
    const modelRef = useRef<any>(null);
    const rafRef = useRef<number>(0);
    const [cubismReady, setCubismReady] = useState(false);

    useEffect(() => {
        if ((window as any).Live2DCubismCore) {
            setCubismReady(true);
            return;
        }
        const script = document.createElement('script');
        script.src = CUBISM_CORE_URL;
        script.onload = () => setCubismReady(true);
        document.body.appendChild(script);
    }, []);

    useEffect(() => {
        if (!cubismReady) return;

        const poll = () => {
            if (modelRef.current) {
                const amp = ttsAudioPlayer.getAmplitude();
                try {
                    modelRef.current.internalModel.parameters.mouthOpen = Math.min(amp * 3, 1);
                } catch { /* model may not be fully initialized yet */ }
            }
            rafRef.current = requestAnimationFrame(poll);
        };

        rafRef.current = requestAnimationFrame(poll);
        return () => cancelAnimationFrame(rafRef.current);
    }, [cubismReady]);

    if (!cubismReady) return null;

    return (
        <div style={{
            position: 'absolute',
            bottom: 0,
            right: 0,
            width: '300px',
            height: '400px',
            pointerEvents: 'none',
            zIndex: 50,
        }}>
            <Live2DModel
                ref={modelRef}
                modelSrc={MODEL_PATH}
                width="100%"
                height="100%"
                hitAreas={[]}
            />
        </div>
    );
}
