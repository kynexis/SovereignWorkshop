import { useEffect, useRef, useState } from 'react';
import { Application } from 'pixi.js';
import { ttsAudioPlayer } from '../services/ttsAudioPlayer';

const CUBISM_CORE_URL = 'https://cubism.live2d.com/sdk-web/cubismcore/live2dcubismcore.min.js';
const MODEL_PATH = '/live2d/models/hiyori/hiyori_free_t08.model3.json';
const CANVAS_WIDTH = 300;
const CANVAS_HEIGHT = 400;

export default function Live2DAvatar() {
    const canvasRef = useRef<HTMLCanvasElement>(null);
    const appRef = useRef<Application | null>(null);
    const modelRef = useRef<any>(null);
    const [engineReady, setEngineReady] = useState(false);

    // 1. Prepare environment sequentially (Load Cubism Core Runtime -> Dynamic Imports)
    useEffect(() => {
        const prepareEngine = async () => {
            // Load Cubism Core if missing
            if (!(window as any).Live2DCubismCore) {
                await new Promise<void>((resolve) => {
                    const script = document.createElement('script');
                    script.src = CUBISM_CORE_URL;
                    script.onload = () => resolve();
                    document.body.appendChild(script);
                });
            }

            // Expose PIXI to window so the engine can discover it if needed
            const PIXI = await import('pixi.js');
            if (!(window as any).PIXI) {
                (window as any).PIXI = PIXI;
            }

            // Now that Live2DCubismCore is guaranteed to be loaded on window,
            // we dynamically import the Live2D engine and register the plugin.
            const { Live2DModel, Live2DPlugin } = await import('untitled-pixi-live2d-engine/cubism');

            // Register the render pipe dynamically with PixiJS v8
            PIXI.extensions.add(Live2DPlugin);

            (window as any).DynamicLive2DModel = Live2DModel;
            setEngineReady(true);
        };

        prepareEngine();
    }, []);

    // 2. Initialize PixiJS v8 + Live2D model once preparation succeeds
    useEffect(() => {
        const canvas = canvasRef.current;
        if (!canvas || !engineReady) return;

        let app: Application | null = null;

        const loadModelAndApp = async () => {
            try {
                // Initialize PixiJS v8 Application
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

                // Load the model using modern hit-test and focus options to clear the deprecation warning
                const Live2DModel = (window as any).DynamicLive2DModel;
                const model = await Live2DModel.from(MODEL_PATH, {
                    autoHitTest: true,
                    autoFocus: true
                });
                modelRef.current = model;

                // Position model in the center of the canvas frame
                model.anchor.set(0.5, 0.5);
                model.x = CANVAS_WIDTH / 2;
                model.y = CANVAS_HEIGHT / 2;

                // Dynamically fit the model to the canvas size
                const ratio = Math.min(CANVAS_WIDTH / model.width, CANVAS_HEIGHT / model.height);
                model.scale.set(ratio * 0.9); // Adjust the multiplier (e.g. 0.9) to scale her up/down

                app.stage.addChild(model);

                // Pipe your existing amplitude analysis straight into the rendering loop
                app.ticker.add(() => {
                    const amp = ttsAudioPlayer.getAmplitude();
                    const mouthValue = Math.min(amp * 3, 1);

                    const internalModel = model.internalModel as any;
                    if (internalModel?.coreModel?.setParameterValueById) {
                        internalModel.coreModel.setParameterValueById('ParamMouthOpenY', mouthValue);
                    }
                });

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