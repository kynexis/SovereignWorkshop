import { useEffect, useRef, useState } from 'react';
import { Application } from 'pixi.js';

const CUBISM_CORE_URL = 'https://cubism.live2d.com/sdk-web/cubismcore/live2dcubismcore.min.js';
const MODEL_PATH = '/live2d/models/zombie_lori/Zombie Lori.model3.json';
const CANVAS_WIDTH = 400;
const CANVAS_HEIGHT = 600;

interface SpeakEventDetail {
    audioUrl?: string;
    base64?: string;
    assistantId?: string;
    index?: number;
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

export function speakAvatarBase64(base64: string, assistantId: string, index: number) {
    window.dispatchEvent(new CustomEvent('avatar-speak', { detail: { base64, assistantId, index } }));
}

export default function Live2DAvatar() {
    const canvasRef = useRef<HTMLCanvasElement>(null);
    const appRef = useRef<Application | null>(null);
    const modelRef = useRef<any>(null);
    const [engineReady, setEngineReady] = useState(false);

    // Queue Refs to protect state across React render cycles
    const audioQueueRef = useRef<{ url: string; index: number; assistantId: string }[]>([]);
    const isPlayingRef = useRef<boolean>(false);
    const expectedIndexRef = useRef<number>(0);
    const currentAssistantIdRef = useRef<string | null>(null);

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
            if (app && app.renderer) {
                try {
                    app.destroy(true, { children: true });
                } catch (e) {
                    if (!String(e).includes('_cancelResize')) {
                        throw e;
                    }
                }
            }
            appRef.current = null;
            modelRef.current = null;
        };
    }, [engineReady]);

    // 3. Listen to Speech Events with Stateful Playback Queue
    useEffect(() => {
        if (!engineReady) return;

        const processQueue = async () => {
            if (isPlayingRef.current || audioQueueRef.current.length === 0) return;

            const nextItem = audioQueueRef.current[0];

            if (nextItem.index > expectedIndexRef.current) {
                console.log(`[Audio Queue] Gap detected! Waiting for chunk #${expectedIndexRef.current}. Next is #${nextItem.index}`);
                return;
            }

            if (nextItem.index < expectedIndexRef.current) {
                console.log(`[Audio Queue] Dropping late/obsolete chunk #${nextItem.index}. Expected was #${expectedIndexRef.current}`);
                audioQueueRef.current.shift();
                void processQueue();
                return;
            }

            // Chunk matches expected sequence. Remove from queue.
            audioQueueRef.current.shift();
            isPlayingRef.current = true;

            const urlToRevoke = nextItem.url;
            const advanceQueue = () => {
                URL.revokeObjectURL(urlToRevoke); // Prevent browser memory leaks
                isPlayingRef.current = false;
                expectedIndexRef.current++;
                void processQueue();
            };

            try {
                console.log(`[Audio Queue] Playing chunk #${nextItem.index} for Assistant ${nextItem.assistantId}`);

                // Wrap native speak callbacks in a Promise to block queue advancement until playback completes
                const speakPromise = new Promise<void>((resolve) => {
                    modelRef.current.speak(nextItem.url, {
                        onFinish: () => {
                            console.log(`[Audio Queue] Finished playing chunk #${nextItem.index} successfully.`);
                            resolve();
                        },
                        onError: (err: any) => {
                            console.error(`[Audio Queue] Native error playing chunk #${nextItem.index}:`, err);
                            resolve(); // Resolve anyway so the queue can recover and advance
                        }
                    });
                });

                await speakPromise;
                advanceQueue();
            } catch (err) {
                console.error(`[Audio Queue] model.speak threw an exception for chunk #${nextItem.index}:`, err);
                advanceQueue();
            }
        };

        const handleSpeakEvent = async (e: Event) => {
            const customEvent = e as CustomEvent<SpeakEventDetail>;
            const { audioUrl, base64, assistantId, index } = customEvent.detail;

            if (!modelRef.current) {
                console.warn("[Live2D speak] Speech event ignored. Live2D Model not loaded.");
                return;
            }

            // Unpack binary data
            let url = audioUrl;
            if (base64 && !url) {
                const response = await fetch(`data:audio/wav;base64,${base64}`);
                const blob = await response.blob();
                url = URL.createObjectURL(blob);
            }

            if (!url) return;

            const resolvedId = assistantId || 'default-session';
            const resolvedIndex = index !== undefined ? index : 0;

            // Context switch: if a new assistant turn starts, wipe pending queues and start clean
            if (currentAssistantIdRef.current !== resolvedId) {
                console.log(`[Audio Queue] Turn context changed from ${currentAssistantIdRef.current} to ${resolvedId}. Wiping queue.`);

                if (modelRef.current?.internalModel?.lipSync?.currentAudio) {
                    try {
                        modelRef.current.internalModel.lipSync.currentAudio.pause();
                    } catch (pauseError) {
                        console.warn("[Audio Queue] Error pausing active model speech:", pauseError);
                    }
                }

                // Revoke old blob URLs still stuck in the queue
                audioQueueRef.current.forEach(item => URL.revokeObjectURL(item.url));
                audioQueueRef.current = [];
                currentAssistantIdRef.current = resolvedId;
                expectedIndexRef.current = 0;
                isPlayingRef.current = false;
            }

            // Add item to queue and sort by index (handles out-of-order network arrival)
            audioQueueRef.current.push({ url, index: resolvedIndex, assistantId: resolvedId });
            audioQueueRef.current.sort((a, b) => a.index - b.index);

            void processQueue();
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