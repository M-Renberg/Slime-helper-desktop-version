// SlimeHelper transparent WebView2 host for 3D VRM (.vrm) and Live2D (.model3.json / .model.json) avatars.

const stage = document.getElementById("stage");
const statusCard = document.getElementById("status-card");
const statusTitle = document.getElementById("status-title");
const statusBody = document.getElementById("status-body");

const state = {
  kind: null,
  modelId: "",
  scale: 1.0,
  lipSyncTarget: 0.0,
  lipSyncCurrent: 0.0,
  lookX: 0.0,
  lookY: 0.0,
  emotion: {
    status: "IDLE",
    vrmExpression: "neutral",
    vrmWeight: 0.0,
    live2dExpression: "neutral",
    live2dMotionGroup: "Idle",
    headTiltDeg: 0.0
  },
  blinkTimer: 2.5,
  blinkProgress: 0.0
};

let activeCleanup = null;
let vrmRuntime = null;
let live2dRuntime = null;
let loadedScripts = new Set();
let loadGeneration = 0;

function postToHost(payload) {
  try {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(payload);
    }
  } catch (_) {
    // Ignore bridge errors when previewed outside WebView2
  }
}

function showStatus(title, message, isError = false) {
  statusTitle.textContent = title;
  statusBody.textContent = message;
  statusCard.classList.toggle("error", isError);
  statusCard.classList.add("visible");
}

function hideStatus() {
  statusCard.classList.remove("visible");
}

function loadClassicScript(url) {
  if (loadedScripts.has(url)) {
    return Promise.resolve();
  }
  return new Promise((resolve, reject) => {
    const script = document.createElement("script");
    script.src = url;
    script.async = false;
    script.onload = () => {
      loadedScripts.add(url);
      resolve();
    };
    script.onerror = () => reject(new Error(`Failed to load script: ${url}`));
    document.head.appendChild(script);
  });
}

function clearStage() {
  if (typeof activeCleanup === "function") {
    try {
      activeCleanup();
    } catch (_) {
      // Ignore cleanup errors
    }
    activeCleanup = null;
  }
  vrmRuntime = null;
  live2dRuntime = null;
  stage.innerHTML = "";
}

async function loadVrmModel(msg, myGen) {
  clearStage();
  showStatus("Loading 3D VRM", `Preparing ${msg.name || "avatar"}...`);

  const [THREE, { GLTFLoader }, { VRMLoaderPlugin, VRMUtils }] = await Promise.all([
    import("three"),
    import("three/addons/loaders/GLTFLoader.js"),
    import("@pixiv/three-vrm")
  ]);
  if (myGen !== loadGeneration) return;

  const width = Math.max(1, stage.clientWidth || window.innerWidth || 250);
  const height = Math.max(1, stage.clientHeight || window.innerHeight || 300);

  const renderer = new THREE.WebGLRenderer({
    alpha: true,
    antialias: true,
    powerPreference: "low-power"
  });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
  renderer.setSize(width, height, false);
  renderer.setClearColor(0x000000, 0);
  renderer.outputColorSpace = THREE.SRGBColorSpace;

  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(28, width / height, 0.1, 20.0);
  camera.position.set(0, 1.32, 2.35);

  const hemi = new THREE.HemisphereLight(0xffffff, 0x3b4261, 1.15);
  scene.add(hemi);

  const keyLight = new THREE.DirectionalLight(0xffffff, 1.25);
  keyLight.position.set(1.2, 2.0, 2.2);
  scene.add(keyLight);

  const rimLight = new THREE.DirectionalLight(0x88ccff, 0.45);
  rimLight.position.set(-1.5, 1.5, -1.5);
  scene.add(rimLight);

  const lookTarget = new THREE.Object3D();
  lookTarget.position.set(0, 1.35, 2.0);
  scene.add(lookTarget);

  const loader = new GLTFLoader();
  loader.register((parser) => new VRMLoaderPlugin(parser));

  let gltf;
  try {
    gltf = await loader.loadAsync(msg.url);
  } catch (err) {
    renderer.dispose();
    throw err;
  }
  if (myGen !== loadGeneration) {
    renderer.dispose();
    return;
  }

  const vrm = gltf.userData.vrm;
  if (!vrm) {
    renderer.dispose();
    throw new Error("File loaded, but no VRM extension data was found.");
  }

  stage.appendChild(renderer.domElement);

  VRMUtils.removeUnnecessaryVertices(gltf.scene);
  VRMUtils.combineSkeletons(gltf.scene);
  vrm.scene.traverse((obj) => {
    obj.frustumCulled = false;
  });

  // Rotate VRM 0.x models to face the camera; VRM 1.0 already faces +Z
  if (vrm.meta && vrm.meta.metaVersion === "0") {
    VRMUtils.rotateVRM0(vrm);
  }

  scene.add(vrm.scene);

  // Relax T-pose arms down into a natural idle posture when humanoid bones exist
  const leftUpperArm = vrm.humanoid?.getNormalizedBoneNode("leftUpperArm");
  const rightUpperArm = vrm.humanoid?.getNormalizedBoneNode("rightUpperArm");
  const leftLowerArm = vrm.humanoid?.getNormalizedBoneNode("leftLowerArm");
  const rightLowerArm = vrm.humanoid?.getNormalizedBoneNode("rightLowerArm");
  if (leftUpperArm) leftUpperArm.rotation.z = 1.12;
  if (rightUpperArm) rightUpperArm.rotation.z = -1.12;
  if (leftLowerArm) leftLowerArm.rotation.z = 0.14;
  if (rightLowerArm) rightLowerArm.rotation.z = -0.14;

  if (vrm.lookAt) {
    vrm.lookAt.target = lookTarget;
  }

  // Frame the model nicely based on its actual bounding box
  const box = new THREE.Box3().setFromObject(vrm.scene);
  const size = new THREE.Vector3();
  const center = new THREE.Vector3();
  box.getSize(size);
  box.getCenter(center);

  const baseHeight = Math.max(0.5, size.y);
  const baseScale = 1.55 / baseHeight;
  const headY = box.min.y + size.y * 0.78;
  camera.position.set(0, headY * baseScale - 0.15, 2.05);
  camera.lookAt(0, (center.y + headY) * 0.5 * baseScale - 0.05, 0);

  function applyScale() {
    const s = baseScale * state.scale;
    vrm.scene.scale.setScalar(s);
    vrm.scene.position.set(-center.x * s, -box.min.y * s, -center.z * s);
  }
  applyScale();

  const expressionWeights = {
    happy: 0,
    angry: 0,
    sad: 0,
    relaxed: 0,
    surprised: 0
  };

  let rafId = 0;
  let lastTime = performance.now();
  let disposed = false;

  const onResize = () => {
    if (disposed) return;
    const w = Math.max(1, stage.clientWidth || window.innerWidth || 250);
    const h = Math.max(1, stage.clientHeight || window.innerHeight || 300);
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
    renderer.setSize(w, h, false);
  };
  window.addEventListener("resize", onResize);

  const animate = (now) => {
    if (disposed) return;
    rafId = requestAnimationFrame(animate);
    const dt = Math.min(0.05, Math.max(0.001, (now - lastTime) / 1000));
    lastTime = now;
    const t = now * 0.001;

    // Smooth lip-sync amplitude
    state.lipSyncCurrent += (state.lipSyncTarget - state.lipSyncCurrent) * Math.min(1, dt * 22);

    // Subtle breathing & idle sway
    const spine = vrm.humanoid?.getNormalizedBoneNode("spine");
    const chest = vrm.humanoid?.getNormalizedBoneNode("chest");
    const head = vrm.humanoid?.getNormalizedBoneNode("head");
    if (spine) {
      spine.rotation.x = Math.sin(t * 1.6) * 0.018;
      spine.rotation.z = Math.sin(t * 0.85) * 0.015;
    }
    if (chest) {
      chest.rotation.x = Math.sin(t * 1.6 - 0.3) * 0.02;
    }
    if (head) {
      const targetYaw = state.lookX * 0.32;
      const targetPitch = -state.lookY * 0.2;
      const targetTilt = (state.emotion.headTiltDeg || 0) * (Math.PI / 180) * 0.55;
      head.rotation.y += (targetYaw - head.rotation.y) * Math.min(1, dt * 8);
      head.rotation.x += (targetPitch - head.rotation.x) * Math.min(1, dt * 8);
      head.rotation.z += (targetTilt - head.rotation.z) * Math.min(1, dt * 6);
    }

    lookTarget.position.set(
      state.lookX * 1.1,
      camera.position.y + 0.05 - state.lookY * 0.7,
      2.2
    );

    // Natural eye blink
    state.blinkTimer -= dt;
    if (state.blinkTimer <= 0) {
      state.blinkProgress = 1.0;
      state.blinkTimer = 2.6 + Math.random() * 3.4;
    }
    let blinkWeight = 0;
    if (state.blinkProgress > 0) {
      state.blinkProgress = Math.max(0, state.blinkProgress - dt * 6.5);
      blinkWeight = Math.sin(state.blinkProgress * Math.PI);
    }
    if (state.emotion.status === "SLEEP") {
      blinkWeight = 0.92;
    }

    if (vrm.expressionManager) {
      for (const name of Object.keys(expressionWeights)) {
        const target = state.emotion.vrmExpression === name ? (state.emotion.vrmWeight || 0) : 0;
        expressionWeights[name] += (target - expressionWeights[name]) * Math.min(1, dt * 8);
        vrm.expressionManager.setValue(name, expressionWeights[name]);
      }

      vrm.expressionManager.setValue("blink", blinkWeight);
      vrm.expressionManager.setValue("aa", Math.min(1, state.lipSyncCurrent * 1.15));
      vrm.expressionManager.setValue("oh", Math.min(0.45, state.lipSyncCurrent * 0.35));
    }

    vrm.update(dt);
    renderer.render(scene, camera);
  };

  vrmRuntime = { applyScale };
  activeCleanup = () => {
    disposed = true;
    cancelAnimationFrame(rafId);
    window.removeEventListener("resize", onResize);
    renderer.dispose();
  };

  hideStatus();
  state.kind = "vrm";
  state.modelId = msg.id || "";
  rafId = requestAnimationFrame(animate);
  postToHost({ type: "modelLoaded", id: state.modelId, kind: "vrm" });
}

async function loadLive2DModel(msg, myGen) {
  clearStage();

  if (!msg.requiresCubismCore) {
    const errText = "Legacy Live2D Cubism 2 (.model.json) is not supported by the Cubism 4 renderer. Please use a Cubism 3/4/5 (.model3.json) or 3D VRM (.vrm) model.";
    showStatus("Cubism 3/4/5 Required", errText, true);
    postToHost({ type: "modelError", message: errText });
    return;
  }

  if (!msg.cubismCoreInstalled) {
    const errText = "Live2D Cubism Core (live2dcubismcore.min.js) is not installed locally. Open Avatar Settings -> Live2D / 3D VRM and click 'Locate Cubism Core'.";
    showStatus("Cubism Core Required", errText, true);
    postToHost({ type: "modelError", message: errText });
    return;
  }

  showStatus("Loading Live2D", `Preparing ${msg.name || "avatar"}...`);

  await loadClassicScript("https://avatars.local/runtime/live2dcubismcore.min.js");
  if (myGen !== loadGeneration) return;

  // pixi-live2d-display@0.4.0 targets PixiJS v6
  await loadClassicScript("https://cdn.jsdelivr.net/npm/pixi.js@6.5.10/dist/browser/pixi.min.js");
  if (myGen !== loadGeneration) return;

  await loadClassicScript("https://cdn.jsdelivr.net/npm/pixi-live2d-display@0.4.0/dist/cubism4.min.js");
  if (myGen !== loadGeneration) return;

  const PIXI = window.PIXI;
  if (!PIXI || !PIXI.live2d || !PIXI.live2d.Live2DModel) {
    throw new Error("Live2D runtime libraries failed to initialize.");
  }

  const width = Math.max(1, stage.clientWidth || window.innerWidth || 250);
  const height = Math.max(1, stage.clientHeight || window.innerHeight || 300);

  const app = new PIXI.Application({
    width,
    height,
    backgroundAlpha: 0,
    antialias: true,
    autoDensity: true,
    resolution: Math.min(window.devicePixelRatio || 1, 2)
  });

  let model;
  try {
    model = await PIXI.live2d.Live2DModel.from(msg.url, {
      autoInteract: false
    });
  } catch (err) {
    app.destroy(true, { children: true, texture: true, baseTexture: true });
    throw err;
  }

  if (myGen !== loadGeneration) {
    app.destroy(true, { children: true, texture: true, baseTexture: true });
    return;
  }

  stage.appendChild(app.view);
  app.stage.addChild(model);

  function layoutModel() {
    const w = Math.max(1, stage.clientWidth || window.innerWidth || 250);
    const h = Math.max(1, stage.clientHeight || window.innerHeight || 300);
    app.renderer.resize(w, h);

    const bounds = model.getLocalBounds();
    const mw = Math.max(1, bounds.width || model.width || 500);
    const mh = Math.max(1, bounds.height || model.height || 500);
    const fitScale = Math.min((w * 0.92) / mw, (h * 0.95) / mh) * state.scale;
    model.scale.set(fitScale);
    model.anchor.set(0.5, 0.5);
    model.position.set(w * 0.5, h * 0.52);
  }
  layoutModel();

  const onResize = () => layoutModel();
  window.addEventListener("resize", onResize);

  const tickerFn = (delta) => {
    const dt = Math.min(0.05, delta / 60);
    state.lipSyncCurrent += (state.lipSyncTarget - state.lipSyncCurrent) * Math.min(1, dt * 22);

    try {
      const core = model.internalModel?.coreModel;
      if (core && typeof core.setParameterValueById === "function") {
        core.setParameterValueById("ParamMouthOpenY", Math.min(1, state.lipSyncCurrent * 1.15));
      } else if (core && typeof core.setParamFloat === "function") {
        core.setParamFloat("PARAM_MOUTH_OPEN_Y", Math.min(1, state.lipSyncCurrent * 1.15));
      }
    } catch (_) {
      // Some models use custom mouth parameter names
    }
  };
  app.ticker.add(tickerFn);

  live2dRuntime = {
    applyScale: layoutModel,
    applyLookAt: () => {
      try {
        const w = stage.clientWidth || 250;
        const h = stage.clientHeight || 300;
        model.focus(w * (0.5 + state.lookX * 0.45), h * (0.45 + state.lookY * 0.45));
      } catch (_) {
        // Ignore if model has no focus controller
      }
    },
    applyEmotion: (emotion) => {
      try {
        if (emotion.live2dExpression) {
          model.expression(emotion.live2dExpression);
        }
        if (emotion.live2dMotionGroup && emotion.live2dMotionGroup !== "Idle") {
          model.motion(emotion.live2dMotionGroup);
        }
      } catch (_) {
        // Expression/motion names vary per Live2D model
      }
    }
  };

  activeCleanup = () => {
    window.removeEventListener("resize", onResize);
    app.ticker.remove(tickerFn);
    app.destroy(true, { children: true, texture: true, baseTexture: true });
  };

  hideStatus();
  state.kind = "live2d";
  state.modelId = msg.id || "";
  postToHost({ type: "modelLoaded", id: state.modelId, kind: "live2d" });
}

async function handleHostMessage(raw) {
  let msg = raw;
  if (typeof raw === "string") {
    try {
      msg = JSON.parse(raw);
    } catch (_) {
      return;
    }
  }
  if (!msg || !msg.type) return;

  switch (msg.type) {
    case "loadModel": {
      const myGen = ++loadGeneration;
      state.scale = typeof msg.scale === "number" ? msg.scale : 1.0;
      try {
        if (msg.kind === "live2d") {
          await loadLive2DModel(msg, myGen);
        } else {
          await loadVrmModel(msg, myGen);
        }
      } catch (err) {
        if (myGen !== loadGeneration) return;
        const message = err && err.message ? err.message : String(err);
        showStatus("Avatar Load Error", message, true);
        postToHost({ type: "modelError", message });
      }
      break;
    }
    case "setEmotion": {
      state.emotion = {
        status: msg.status || "IDLE",
        vrmExpression: msg.vrmExpression || "neutral",
        vrmWeight: typeof msg.vrmWeight === "number" ? msg.vrmWeight : 0,
        live2dExpression: msg.live2dExpression || "neutral",
        live2dMotionGroup: msg.live2dMotionGroup || "Idle",
        headTiltDeg: typeof msg.headTiltDeg === "number" ? msg.headTiltDeg : 0
      };
      if (live2dRuntime) {
        live2dRuntime.applyEmotion(state.emotion);
      }
      break;
    }
    case "setLipSync": {
      state.lipSyncTarget = typeof msg.amplitude === "number" ? msg.amplitude : 0;
      break;
    }
    case "setLookAt": {
      state.lookX = typeof msg.x === "number" ? msg.x : 0;
      state.lookY = typeof msg.y === "number" ? msg.y : 0;
      if (live2dRuntime) {
        live2dRuntime.applyLookAt();
      }
      break;
    }
    case "setScale": {
      state.scale = typeof msg.scale === "number" ? msg.scale : 1.0;
      if (vrmRuntime) vrmRuntime.applyScale();
      if (live2dRuntime) live2dRuntime.applyScale();
      break;
    }
  }
}

// Forward pointer interactions to WPF host so dragging, poking, double-click chat, and right-click menu work naturally
let pointerDownPos = null;
stage.addEventListener("pointerdown", (e) => {
  if (e.button === 0) {
    pointerDownPos = { x: e.screenX, y: e.screenY };
    postToHost({ type: "pointerDown" });
  }
});

stage.addEventListener("click", (e) => {
  if (e.button !== 0) return;
  if (pointerDownPos) {
    const dx = Math.abs(e.screenX - pointerDownPos.x);
    const dy = Math.abs(e.screenY - pointerDownPos.y);
    pointerDownPos = null;
    if (dx + dy > 6) return;
  }
  postToHost({ type: "poke" });
});

stage.addEventListener("dblclick", (e) => {
  if (e.button !== 0) return;
  postToHost({ type: "openChat" });
});

stage.addEventListener("contextmenu", (e) => {
  e.preventDefault();
  postToHost({ type: "contextMenu" });
});

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener("message", (event) => {
    handleHostMessage(event.data);
  });
}

postToHost({ type: "ready" });
