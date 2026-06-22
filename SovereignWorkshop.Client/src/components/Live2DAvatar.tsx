import { useEffect, useRef, useState } from 'react';
import { Application } from 'pixi.js';

const CUBISM_CORE_URL = 'https://cubism.live2d.com/sdk-web/cubismcore/live2dcubismcore.min.js';
const MODEL_PATH = '/live2d/models/zombie_lori/Zombie Lori.model3.json';
const CANVAS_WIDTH = 400;
const CANVAS_HEIGHT = 600;

interface SpeakEventDetail {
    audioUrl?: string;
    base64?: string;
}

// --- GLOBAL DISPATCHERS & TOGGLES ---
if (typeof window !== 'undefined') {
    (window as any).avatarToggles = {
        showTalisman1: false,
    };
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

                (window as any).myModel = model; // Expose the model globally for console debugging

                const coreModel = model.internalModel.coreModel as any;

                // --- DYNAMIC ARTMESH INTERCEPTION (Watermark Override) ---
                if (coreModel && typeof coreModel.getDrawableOpacity === 'function') {
                    // 1. Resolve the string ID "ArtMesh305" to its real internal array index
                    let watermarkMeshIndex = -1;
                    const drawableIDs = model.internalModel.getDrawableIDs();

                    for (let i = 0; i < drawableIDs.length; i++) {
                        const idObj = drawableIDs[i];
                        const idStr = idObj?._id?.s || idObj;
                        if (idStr === 'ArtMesh305') {
                            watermarkMeshIndex = i;
                            break;
                        }
                    }

                    // 2. Override the WebGL opacity checker
                    if (watermarkMeshIndex !== -1) {
                        console.log(`[ArtMesh Override] Watermark ArtMesh305 mapped to index: ${watermarkMeshIndex}`);

                        const originalGetDrawableOpacity = coreModel.getDrawableOpacity;

                        coreModel.getDrawableOpacity = function (index: number) {
                            if (index === watermarkMeshIndex) {
                                const toggles = (window as any).avatarToggles;
                                // Dynamically return 1.0 (visible) or 0.0 (hidden) on every frame tick!
                                return toggles?.showWatermark ? 1.0 : 0.0;
                            }
                            return originalGetDrawableOpacity.call(coreModel, index);
                        };
                    } else {
                        console.warn("[ArtMesh Override] Could not find ArtMesh305 in model drawables.");
                    }
                }

                model.anchor.set(0.5, 0.5);

                // Calculate the base fitting ratio
                const ratio = Math.min(CANVAS_WIDTH / model.width, CANVAS_HEIGHT / model.height);

                // 1. Zoom in by multiplying the ratio (e.g., 2.4x larger)
                const modelScaleAdjustment = 2.4;
                model.scale.set(ratio * modelScaleAdjustment);

                // 2. Adjust the Y position so the body anchors nicely at the bottom
                model.x = CANVAS_WIDTH / 2;
                model.y = (CANVAS_HEIGHT / 2) + 40;

                // --- PERMANENTLY DISABLE IDLE MOTIONS ---
                if (model.internalModel?.motionManager) {
                    console.log("[Live2D Model] Permanently disabling idle motions to allow clean lipsync.");
                    model.internalModel.motionManager.groups.idle = "none";
                    model.internalModel.motionManager.stopAllMotions();
                }

                // --- SECURE LOW-LEVEL CORE UPDATE OVERRIDE ---
                if (model.internalModel) {
                    const internalModel = model.internalModel;
                    const coreModel = internalModel.coreModel as any;

                    if (coreModel && typeof coreModel.update === 'function') {
                        const originalCoreUpdate = coreModel.update;

                        coreModel.update = function () {
                            const toggles = (window as any).avatarToggles;

                            if (toggles) {
                                setPartOpacityById(coreModel, 'Part113', toggles.showTalisman1 ? 1.0 : 0.0);
                            }

                            originalCoreUpdate.call(coreModel);
                        };
                    }
                }

                app.stage.addChild(model);

                // --- DIAGNOSTIC: PRINT CLICKABLE HIT AREAS ---
                if (model.internalModel?.hitAreas) {
                    console.log("=== CLICKABLE HIT AREAS ON THIS MODEL ===");
                    console.log(Object.keys(model.internalModel.hitAreas));
                }

                // --- DIAGNOSTIC: PRINT ALL PARAMETERS WITH RESOLVED NAMES ---
                if (coreModel && typeof coreModel.getParameterCount === 'function') {
                    console.log("=== LIVE2D MODEL PARAMETERS DIAGNOSTIC ===");
                    try {
                        const paramCount = coreModel.getParameterCount();
                        for (let i = 0; i < paramCount; i++) {
                            const idObj = coreModel.getParameterId(i);
                            const id = idObj?._id?.s || idObj;

                            const val = coreModel.getParameterValueByIndex(i);
                            const min = coreModel.getParameterMinimumValue(i);
                            const max = coreModel.getParameterMaximumValue(i);
                            const def = coreModel.getParameterDefaultValue(i);

                            console.log(`Param [${i}]: ${id} | Val: ${val} | Range: [${min}, ${max}] | Default: ${def}`);
                        }
                    } catch (e) {
                        console.error("Failed to read parameters:", e);
                    }
                    console.log("==========================================");
                }

                // --- DIAGNOSTIC: LIST PLAYABLE ANIMATIONS ---
                if (model.internalModel?.settings) {
                    const settings = model.internalModel.settings as any;

                    // Print all preloaded expressions (Capital Name fallback)
                    const expressions = settings.expressions?.map((e: any) => e.Name || e.name) || [];
                    console.log("=== PLAYABLE EXPRESSIONS (Smooth Transitions) ===");
                    console.log(expressions);

                    // Print all preloaded motion groups
                    const motions = Object.keys(settings.motions || {});
                    console.log("=== PLAYABLE MOTIONS (Keyframe Animations) ===");
                    console.log(motions);
                }

                // --- DIAGNOSTIC: LIST DRAWABLE IDS ---
                console.log("=== ALL DRAWABLE IDs ===");
                console.log(model.internalModel.getDrawableIDs());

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
            pointerEvents: 'auto',
            zIndex: 1500,
        }}>
            <canvas ref={canvasRef} />
        </div>
    );
}

// Helper function to set part opacity by string ID (defined safely outside the React render loop)
function setPartOpacityById(coreModel: any, targetId: string, opacity: number) {
    if (!coreModel || typeof coreModel.getPartCount !== 'function') return;
    const partCount = coreModel.getPartCount();
    for (let i = 0; i < partCount; i++) {
        const partIdObj = coreModel.getPartId(i);
        const idStr = partIdObj?._id?.s || partIdObj;
        if (idStr === targetId) {
            coreModel.setPartOpacityByIndex(i, opacity);
            break;
        }
    }
}