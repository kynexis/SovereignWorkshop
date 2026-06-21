import { useEffect, useRef, useState } from 'react';
import { Application } from 'pixi.js';

const CUBISM_CORE_URL = 'https://cubism.live2d.com/sdk-web/cubismcore/live2dcubismcore.min.js';
const MODEL_PATH = '/live2d/models/hiyori/hiyori_free_t08.model3.json';
const CANVAS_WIDTH = 300;
const CANVAS_HEIGHT = 400;

interface SpeakEventDetail {
    audioUrl?: string;
    base64?: string;
}

// --- GLOBAL DISPATCHERS ---
export function speakAvatar(audioUrl: string) {
    window.dispatchEvent(new CustomEvent('avatar-speak', { detail: { audioUrl } }));
}

export function speakAvatarBase64(base64: string) {
    window.dispatchEvent(new CustomEvent('avatar-speak', { detail: { base64 } }));
}

export default function Live2DAvatar() {
    const canvasRef = useRef<HTMLCanvasElement>(null);
    const appRef = useRef<Application | null>(null);
    const modelRef = useRef<any>(null);
    const [engineReady, setEngineReady] = useState(false);

    // 1. Prepare environment sequentially
    useEffect(() => {
        const prepareEngine = async () => {
            if (!(window as any).Live2DCubismCore) {
                await new Promise<void>((resolve) => {
                    const script = document.createElement('script');
                    script.src = CUBISM_CORE_URL;
                    script.onload = () => resolve();
                    document.body.appendChild(script);
                });
            }

            const PIXI = await import('pixi.js');
            if (!(window as any).PIXI) {
                (window as any).PIXI = PIXI;
            }

            const { Live2DModel, Live2DPlugin } = await import('untitled-pixi-live2d-engine/cubism');
            PIXI.extensions.add(Live2DPlugin);

            (window as any).DynamicLive2DModel = Live2DModel;
            setEngineReady(true);
        };

        prepareEngine();
    }, []);

    // 2. Initialize PixiJS + Live2D Model
    useEffect(() => {
        const canvas = canvasRef.current;
        if (!canvas || !engineReady) return;

        let app: Application | null = null;

        const loadModelAndApp = async () => {
            try {
                app = new Application();
                await app.init({
                    canvas: canvas,
                    width: CANVAS_WIDTH,
                    height: CANVAS_HEIGHT,
                    backgroundAlpha: 0,
                    antialias: true,
                    resolution: window.devicePixelRatio || 1,
                    autoDensity: true
                });
                appRef.current = app;

                const Live2DModel = (window as any).DynamicLive2DModel;

                const model = await Live2DModel.from(MODEL_PATH, {
                    autoHitTest: true,
                    autoFocus: true,
                    autoInteract: true
                });
                modelRef.current = model;

                model.anchor.set(0.5, 0.5);
                model.x = CANVAS_WIDTH / 2;
                model.y = CANVAS_HEIGHT / 2;

                const ratio = Math.min(CANVAS_WIDTH / model.width, CANVAS_HEIGHT / model.height);
                model.scale.set(ratio * 0.9);

                // --- PERMANENTLY DISABLE IDLE MOTIONS ---
                // Stops the looping motions but preserves blinking, physics sway, and breathing
                if (model.internalModel?.motionManager) {
                    console.log("[Live2D Model] Permanently disabling idle motions to allow clean lipsync.");
                    model.internalModel.motionManager.groups.idle = "none";
                    model.internalModel.motionManager.stopAllMotions();
                }

                app.stage.addChild(model);

            } catch (err) {
                console.error("Failed to initialize PixiJS application or load model:", err);
            }
        };

        loadModelAndApp();

        return () => {
            if (app) {
                app.destroy(true, { children: true });
            }
            appRef.current = null;
            modelRef.current = null;
        };
    }, [engineReady]);

    // 3. Listen to Speech Events
    useEffect(() => {
        if (!engineReady) return;

        const handleSpeakEvent = async (e: Event) => {
            const customEvent = e as CustomEvent<SpeakEventDetail>;
            const { audioUrl, base64 } = customEvent.detail;

            console.log(`[Live2D speak] Speech event captured. Model ready: ${!!modelRef.current}`);

            if (!modelRef.current) {
                console.warn("[Live2D speak] Speech event received, but the Live2D model is still loading.");
                return;
            }

            try {
                let url = audioUrl;

                // Convert base64 WAV string to local Blob URL
                if (base64 && !url) {
                    const response = await fetch(`data:audio/wav;base64,${base64}`);
                    const blob = await response.blob();
                    url = URL.createObjectURL(blob);
                }

                if (url) {
                    console.log("[Live2D speak] Invoking native model.speak with URL:", url);
                    await modelRef.current.speak(url);
                }
            } catch (err) {
                console.error("Failed playing native lip-sync speech:", err);
            }
        };

        console.log("[Live2D Listener] Registering 'avatar-speak' window event listener.");
        window.addEventListener('avatar-speak', handleSpeakEvent);

        return () => {
            console.log("[Live2D Listener] Cleaning up 'avatar-speak' window event listener.");
            window.removeEventListener('avatar-speak', handleSpeakEvent);
        };
    }, [engineReady]);

    if (!engineReady) return null;

    return (
        <div style={{
            position: 'absolute',
            bottom: 0,
            right: 0,
            width: `${CANVAS_WIDTH}px`,
            height: `${CANVAS_HEIGHT}px`,
            pointerEvents: 'none',
            zIndex: 1500,
        }}>
            <canvas ref={canvasRef} />
        </div>
    );
}