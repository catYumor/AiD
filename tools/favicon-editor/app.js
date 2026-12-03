(() => {
  "use strict";

  // ---------------------------------------------------------------- constants
  const DEFAULT_PALETTE = [
    "transparent", "#ffffff", "#000000", "#7e7e7e", "#3c3c3c", "#1a1a1a",
    "#f2b84b", "#e22718", "#1c69d4", "#0066b1", "#3d8bb5", "#c0504d",
    "#0fa336", "#0653b6", "#bbbbbb", "#e6e6e6",
  ];
  const ICO_SIZES = [16, 32, 48];
  const MAX_HISTORY = 80;
  const STORAGE_KEY = "aid.favicon-editor.custom-colors";
  const RECENT_KEY = "aid.favicon-editor.recent";

  // ---------------------------------------------------------------- state
  const state = {
    width: 32,
    height: 32,
    scale: 18,
    showGrid: true,
    tool: "brush",
    color: "#ffffff",
    pixels: new Array(32 * 32).fill(null),
    recent: loadJson(RECENT_KEY, []),
    custom: loadJson(STORAGE_KEY, []),
    undo: [],
    redo: [],
    dragging: false,
    strokeStarted: false,
    hoverX: -1,
    hoverY: -1,
  };

  // ---------------------------------------------------------------- dom
  const $ = (id) => document.getElementById(id);
  const gridCanvas = $("gridCanvas");
  const ctx = gridCanvas.getContext("2d");
  const widthInput = $("widthInput");
  const heightInput = $("heightInput");
  const zoom = $("zoom");
  const zoomOut = $("zoomOut");
  const palette = $("palette");
  const recent = $("recent");
  const currentSwatch = $("currentSwatch");
  const hexInput = $("hexInput");
  const colorInput = $("colorInput");
  const colorTrigger = $("colorTrigger");
  const gridToggle = $("gridToggle");
  const dimsMeta = $("dimsMeta");
  const colorsMeta = $("colorsMeta");
  const canvasMeta = $("canvasMeta");
  const cellMeta = $("cellMeta");
  const hoverInfo = $("hoverInfo");
  const statusText = $("statusText");
  const faviconLink = $("faviconLink");
  const canvasWrap = $("canvasWrap");
  const previews = [16, 32, 48].map((size) => ({ size, canvas: $("preview" + size) }));

  // ---------------------------------------------------------------- helpers
  function loadJson(key, fallback) {
    try {
      const value = JSON.parse(localStorage.getItem(key) || "null");
      return Array.isArray(value) ? value : fallback;
    } catch {
      return fallback;
    }
  }

  function storeJson(key, value) {
    try { localStorage.setItem(key, JSON.stringify(value)); } catch { /* file:// may block */ }
  }

  function clampInt(value, min, max, fallback) {
    const n = Number.parseInt(value, 10);
    if (!Number.isFinite(n)) return fallback;
    return Math.min(max, Math.max(min, n));
  }

  function normalizeHex(value) {
    if (!value) return null;
    const raw = String(value).trim().toLowerCase();
    if (raw === "transparent" || raw === "none") return "transparent";
    let hex = raw.startsWith("#") ? raw.slice(1) : raw;
    if (hex.length === 3) hex = hex.split("").map((c) => c + c).join("");
    if (!/^[0-9a-f]{6}$/.test(hex)) return null;
    return "#" + hex;
  }

  function isTransparent(color) {
    return color === "transparent" || color === null;
  }

  function hexToRgb(hex) {
    const n = Number.parseInt(hex.slice(1), 16);
    return { r: (n >> 16) & 255, g: (n >> 8) & 255, b: n & 255 };
  }

  function rgbToHex(r, g, b) {
    return "#" + [r, g, b].map((n) => n.toString(16).padStart(2, "0")).join("");
  }

  function setStatus(text) {
    statusText.textContent = text;
  }

  function clampScale(scale) {
    return Math.min(48, Math.max(2, Math.floor(scale)));
  }

  // ---------------------------------------------------------------- pixels
  function snapshot() {
    return { width: state.width, height: state.height, pixels: state.pixels.slice() };
  }

  function pushUndo() {
    state.undo.push(snapshot());
    if (state.undo.length > MAX_HISTORY) state.undo.shift();
    state.redo.length = 0;
    updateHistoryButtons();
  }

  function restore(snapshotValue) {
    state.width = snapshotValue.width;
    state.height = snapshotValue.height;
    state.pixels = snapshotValue.pixels.slice();
    widthInput.value = String(state.width);
    heightInput.value = String(state.height);
    resizeCanvasElement();
    drawAll();
  }

  function undo() {
    const previous = state.undo.pop();
    if (!previous) return;
    state.redo.push(snapshot());
    restore(previous);
    setStatus("已撤销");
  }

  function redo() {
    const next = state.redo.pop();
    if (!next) return;
    state.undo.push(snapshot());
    restore(next);
    setStatus("已重做");
  }

  function updateHistoryButtons() {
    $("undoBtn").disabled = state.undo.length === 0;
    $("redoBtn").disabled = state.redo.length === 0;
  }

  // ---------------------------------------------------------------- canvas
  function resizeCanvasElement() {
    const dpr = window.devicePixelRatio || 1;
    const cssWidth = state.width * state.scale;
    const cssHeight = state.height * state.scale;
    gridCanvas.width = Math.max(1, Math.round(cssWidth * dpr));
    gridCanvas.height = Math.max(1, Math.round(cssHeight * dpr));
    gridCanvas.style.width = cssWidth + "px";
    gridCanvas.style.height = cssHeight + "px";
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }

  function drawGrid() {
    const s = state.scale;
    const w = state.width * s;
    const h = state.height * s;
    ctx.clearRect(0, 0, w, h);

    for (let y = 0; y < state.height; y++) {
      for (let x = 0; x < state.width; x++) {
        const color = state.pixels[y * state.width + x];
        if (isTransparent(color)) continue;
        ctx.fillStyle = color;
        ctx.fillRect(x * s, y * s, s, s);
      }
    }

    if (state.showGrid && s >= 4) {
      ctx.strokeStyle = "rgba(255,255,255,.10)";
      ctx.lineWidth = 1;
      ctx.beginPath();
      for (let x = 1; x < state.width; x++) {
        const px = Math.round(x * s) + .5;
        ctx.moveTo(px, 0);
        ctx.lineTo(px, h);
      }
      for (let y = 1; y < state.height; y++) {
        const py = Math.round(y * s) + .5;
        ctx.moveTo(0, py);
        ctx.lineTo(w, py);
      }
      ctx.stroke();
    }

    if (state.hoverX >= 0 && state.hoverY >= 0) {
      ctx.strokeStyle = "#ffffff";
      ctx.lineWidth = 1;
      ctx.strokeRect(state.hoverX * s + .5, state.hoverY * s + .5, s - 1, s - 1);
    }
  }

  function drawAll() {
    drawGrid();
    drawPreviews();
    updateMeta();
    updateFavicon();
  }

  function drawPreviews() {
    const source = document.createElement("canvas");
    source.width = state.width;
    source.height = state.height;
    const sctx = source.getContext("2d");
    for (let y = 0; y < state.height; y++) {
      for (let x = 0; x < state.width; x++) {
        const color = state.pixels[y * state.width + x];
        if (isTransparent(color)) continue;
        sctx.fillStyle = color;
        sctx.fillRect(x, y, 1, 1);
      }
    }

    for (const { size, canvas } of previews) {
      const pctx = canvas.getContext("2d");
      pctx.clearRect(0, 0, size, size);
      pctx.imageSmoothingEnabled = false;
      pctx.drawImage(source, 0, 0, size, size);
    }
  }

  function updateMeta() {
    let used = 0;
    const seen = new Set();
    for (const color of state.pixels) {
      if (isTransparent(color)) continue;
      used++;
      if (seen.size < 64) seen.add(color);
    }
    dimsMeta.textContent = `${state.width} × ${state.height}`;
    colorsMeta.textContent = `${seen.size} colors`;
    canvasMeta.textContent = `${state.width} × ${state.height}`;
    cellMeta.textContent = `${state.scale} px / 格`;
    zoomOut.textContent = state.scale + "px";
    zoom.value = String(state.scale);
    hoverInfo.textContent = state.hoverX >= 0 && state.hoverY >= 0
      ? `${state.hoverX}, ${state.hoverY}` : "—";
  }

  function updateFavicon() {
    const canvas = document.createElement("canvas");
    canvas.width = 32;
    canvas.height = 32;
    const c = canvas.getContext("2d");
    const source = document.createElement("canvas");
    source.width = state.width;
    source.height = state.height;
    const sctx = source.getContext("2d");
    for (let y = 0; y < state.height; y++) {
      for (let x = 0; x < state.width; x++) {
        const color = state.pixels[y * state.width + x];
        if (isTransparent(color)) continue;
        sctx.fillStyle = color;
        sctx.fillRect(x, y, 1, 1);
      }
    }
    c.imageSmoothingEnabled = false;
    c.drawImage(source, 0, 0, 32, 32);
    faviconLink.href = canvas.toDataURL("image/png");
  }

  // ---------------------------------------------------------------- palette
  function allPaletteColors() {
    const seen = new Set();
    const colors = [];
    for (const color of [...DEFAULT_PALETTE, ...state.custom]) {
      const key = color === "transparent" ? "transparent" : color.toLowerCase();
      if (seen.has(key)) continue;
      seen.add(key);
      colors.push(key);
    }
    return colors.slice(0, 40);
  }

  function renderPalette() {
    palette.textContent = "";
    for (const color of allPaletteColors()) {
      const button = document.createElement("button");
      button.type = "button";
      button.title = color;
      button.dataset.color = color;
      if (isTransparent(color)) {
        button.classList.add("transparent");
        button.setAttribute("aria-label", "透明");
      } else {
        button.style.background = color;
        button.setAttribute("aria-label", color);
      }
      if (color === state.color) button.classList.add("selected");
      button.addEventListener("click", () => {
        setColor(color);
        setStatus(isTransparent(color) ? "笔刷：透明（擦除）" : "笔刷：" + color.toUpperCase());
      });
      palette.appendChild(button);
    }
    renderRecent();
  }

  function renderRecent() {
    recent.textContent = "";
    for (const color of state.recent) {
      const button = document.createElement("button");
      button.type = "button";
      button.title = color;
      button.style.background = color;
      button.setAttribute("aria-label", color);
      button.addEventListener("click", () => setColor(color));
      recent.appendChild(button);
    }
  }

  function setColor(color) {
    state.color = color;
    if (isTransparent(color)) {
      currentSwatch.style.background = "";
      currentSwatch.classList.add("transparent");
      colorTrigger.style.background = "";
      colorTrigger.classList.add("transparent");
      hexInput.value = "TRANSPARENT";
      currentSwatch.title = "透明";
      colorInput.value = "#000000";
    } else {
      currentSwatch.style.background = color;
      currentSwatch.classList.remove("transparent");
      colorTrigger.style.background = color;
      colorTrigger.classList.remove("transparent");
      hexInput.value = color.toUpperCase();
      currentSwatch.title = color.toUpperCase();
      colorInput.value = color;
    }
    document.querySelectorAll("#palette button").forEach((button) => {
      button.classList.toggle("selected", button.dataset.color === color);
    });
  }

  function addRecent(color) {
    if (isTransparent(color)) return;
    const list = [color, ...state.recent.filter((c) => c !== color)].slice(0, 8);
    state.recent = list;
    storeJson(RECENT_KEY, list);
    renderRecent();
  }

  // ---------------------------------------------------------------- painting
  function pixelIndex(x, y) {
    if (x < 0 || y < 0 || x >= state.width || y >= state.height) return -1;
    return y * state.width + x;
  }

  function paintPixel(x, y, color) {
    const index = pixelIndex(x, y);
    if (index < 0) return;
    const next = isTransparent(color) ? null : color;
    if (state.pixels[index] === next) return;
    state.pixels[index] = next;
    state.strokeStarted = true;
    drawAll();
  }

  function floodFill(x, y) {
    const start = pixelIndex(x, y);
    if (start < 0) return;
    const before = state.pixels[start];
    const after = isTransparent(state.color) ? null : state.color;
    if (before === after) return;
    const targetWidth = state.width;
    const targetHeight = state.height;
    const stack = [[x, y]];
    const seen = new Uint8Array(targetWidth * targetHeight);
    while (stack.length) {
      const [cx, cy] = stack.pop();
      const index = pixelIndex(cx, cy);
      if (index < 0 || seen[index]) continue;
      if (state.pixels[index] !== before) continue;
      seen[index] = 1;
      state.pixels[index] = after;
      stack.push([cx + 1, cy], [cx - 1, cy], [cx, cy + 1], [cx, cy - 1]);
    }
    state.strokeStarted = false;
    drawAll();
    setStatus(`已填充 ${x}, ${y}`);
  }

  // ---------------------------------------------------------------- geometry
  function resizeCanvasPreserving(w, h) {
    const next = new Array(w * h).fill(null);
    const copyW = Math.min(w, state.width);
    const copyH = Math.min(h, state.height);
    for (let y = 0; y < copyH; y++) {
      for (let x = 0; x < copyW; x++) {
        next[y * w + x] = state.pixels[y * state.width + x];
      }
    }
    state.width = w;
    state.height = h;
    state.pixels = next;
    state.undo = [];
    state.redo = [];
    updateHistoryButtons();
    resizeCanvasElement();
    drawAll();
    fitCanvas(false);
    setStatus(`画布 ${w} × ${h}`);
  }

  function applyInputSize() {
    const w = clampInt(widthInput.value, 1, 256, state.width);
    const h = clampInt(heightInput.value, 1, 256, state.height);
    widthInput.value = String(w);
    heightInput.value = String(h);
    if (w === state.width && h === state.height) return;
    pushUndo();
    resizeCanvasPreserving(w, h);
  }

  function fitCanvas(announce = true) {
    const availableW = Math.max(64, canvasWrap.clientWidth - 56);
    const availableH = Math.max(64, canvasWrap.clientHeight - 56);
    const scale = clampScale(Math.min(availableW / state.width, availableH / state.height));
    state.scale = scale;
    resizeCanvasElement();
    drawAll();
    if (announce) setStatus("已按窗口适配显示格子");
  }

  // ---------------------------------------------------------------- pointer
  function pointerPixel(event) {
    const rect = gridCanvas.getBoundingClientRect();
    return {
      x: Math.floor((event.clientX - rect.left) / state.scale),
      y: Math.floor((event.clientY - rect.top) / state.scale),
    };
  }

  function handlePointerDown(event) {
    event.preventDefault();
    const { x, y } = pointerPixel(event);
    state.hoverX = x;
    state.hoverY = y;
    if (event.button === 2) {
      pushUndo();
      state.dragging = true;
      state.strokeStarted = false;
      paintPixel(x, y, "transparent");
      return;
    }
    if (state.tool === "pick") {
      const color = state.pixels[pixelIndex(x, y)];
      if (color) {
        setColor(color);
        addRecent(color);
        setStatus("取色：" + color.toUpperCase());
      } else {
        setStatus("该像素是透明");
      }
      return;
    }
    if (state.tool === "fill") {
      pushUndo();
      floodFill(x, y);
      return;
    }
    pushUndo();
    state.dragging = true;
    state.strokeStarted = false;
    paintPixel(x, y, state.tool === "eraser" ? "transparent" : state.color);
  }

  function handlePointerMove(event) {
    const { x, y } = pointerPixel(event);
    const moved = x !== state.hoverX || y !== state.hoverY;
    state.hoverX = x;
    state.hoverY = y;
    if (state.dragging && (state.tool === "brush" || state.tool === "eraser" || event.buttons === 2)) {
      paintPixel(x, y, state.tool === "eraser" || event.buttons === 2 ? "transparent" : state.color);
    } else if (moved) {
      drawGrid();
      updateMeta();
    }
  }

  function handlePointerUp() {
    if (state.dragging) {
      state.dragging = false;
      updateHistoryButtons();
    }
  }

  function handlePointerLeave() {
    state.hoverX = -1;
    state.hoverY = -1;
    state.dragging = false;
    drawGrid();
    updateMeta();
  }

  // ---------------------------------------------------------------- export
  function renderNativeCanvas(width = state.width, height = state.height, size = null) {
    const canvas = document.createElement("canvas");
    canvas.width = size ?? width;
    canvas.height = size ?? height;
    const c = canvas.getContext("2d");
    const source = document.createElement("canvas");
    source.width = width;
    source.height = height;
    const sctx = source.getContext("2d");
    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        const color = state.pixels[y * width + x];
        if (isTransparent(color)) continue;
        sctx.fillStyle = color;
        sctx.fillRect(x, y, 1, 1);
      }
    }
    c.imageSmoothingEnabled = false;
    c.drawImage(source, 0, 0, canvas.width, canvas.height);
    return canvas;
  }

  function downloadBlob(blob, filename) {
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 3000);
  }

  function toBlob(canvas) {
    return new Promise((resolve) => canvas.toBlob(resolve, "image/png"));
  }

  async function exportPng() {
    const canvas = renderNativeCanvas();
    const blob = await toBlob(canvas);
    if (!blob) {
      setStatus("PNG 导出失败");
      return;
    }
    downloadBlob(blob, `favicon-${state.width}x${state.height}.png`);
    setStatus(`已导出 PNG ${state.width} × ${state.height}`);
  }

  async function exportIco() {
    const canvases = ICO_SIZES.map((size) => renderNativeCanvas(state.width, state.height, size));
    const pngs = [];
    for (const canvas of canvases) {
      const blob = await toBlob(canvas);
      pngs.push(new Uint8Array(await blob.arrayBuffer()));
    }

    const headerSize = 6;
    const entrySize = 16;
    const dataSize = pngs.reduce((sum, data) => sum + data.length, 0);
    const buffer = new ArrayBuffer(headerSize + entrySize * pngs.length + dataSize);
    const view = new DataView(buffer);
    const bytes = new Uint8Array(buffer);
    view.setUint16(0, 0, true);
    view.setUint16(2, 1, true);
    view.setUint16(4, pngs.length, true);

    let offset = headerSize + entrySize * pngs.length;
    pngs.forEach((data, index) => {
      const entry = headerSize + index * entrySize;
      const size = ICO_SIZES[index];
      bytes[entry] = size >= 256 ? 0 : size;
      bytes[entry + 1] = size >= 256 ? 0 : size;
      bytes[entry + 2] = 0;
      bytes[entry + 3] = 0;
      view.setUint16(entry + 4, 1, true);
      view.setUint16(entry + 6, 32, true);
      view.setUint32(entry + 8, data.length, true);
      view.setUint32(entry + 12, offset, true);
      bytes.set(data, offset);
      offset += data.length;
    });

    downloadBlob(new Blob([buffer], { type: "image/x-icon" }), "favicon.ico");
    setStatus("已导出 favicon.ico（16 / 32 / 48）");
  }

  // ---------------------------------------------------------------- import
  function importImage(file) {
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => {
      const image = new Image();
      image.onload = () => {
        pushUndo();
        const source = document.createElement("canvas");
        source.width = state.width;
        source.height = state.height;
        const c = source.getContext("2d");
        c.imageSmoothingEnabled = false;
        c.clearRect(0, 0, state.width, state.height);
        c.drawImage(image, 0, 0, state.width, state.height);
        const data = c.getImageData(0, 0, state.width, state.height).data;
        for (let i = 0; i < state.width * state.height; i++) {
          const alpha = data[i * 4 + 3];
          state.pixels[i] = alpha < 8
            ? null
            : rgbToHex(data[i * 4], data[i * 4 + 1], data[i * 4 + 2]);
        }
        drawAll();
        setStatus("已导入图片并按当前像素尺寸重采样");
      };
      image.src = String(reader.result);
    };
    reader.readAsDataURL(file);
  }

  // ---------------------------------------------------------------- bindings
  $("undoBtn").addEventListener("click", undo);
  $("redoBtn").addEventListener("click", redo);
  $("clearBtn").addEventListener("click", () => {
    if (state.pixels.every((c) => isTransparent(c))) return;
    pushUndo();
    state.pixels = new Array(state.width * state.height).fill(null);
    drawAll();
    setStatus("画布已清空");
  });
  $("fitBtn").addEventListener("click", () => fitCanvas(true));
  $("exportPng").addEventListener("click", exportPng);
  $("exportIco").addEventListener("click", exportIco);
  $("importBtn").addEventListener("click", () => $("fileInput").click());
  $("fileInput").addEventListener("change", (event) => {
    importImage(event.target.files && event.target.files[0]);
    event.target.value = "";
  });

  document.querySelectorAll("[data-tool]").forEach((button) => {
    button.addEventListener("click", () => {
      document.querySelectorAll("[data-tool]").forEach((item) => item.classList.remove("active"));
      button.classList.add("active");
      state.tool = button.dataset.tool;
      setStatus("工具：" + button.querySelector("span").textContent);
    });
  });

  zoom.addEventListener("input", () => {
    state.scale = clampScale(Number(zoom.value));
    resizeCanvasElement();
    drawAll();
  });

  gridToggle.addEventListener("change", () => {
    state.showGrid = gridToggle.checked;
    drawAll();
  });

  widthInput.addEventListener("change", applyInputSize);
  heightInput.addEventListener("change", applyInputSize);
  document.querySelectorAll("[data-preset]").forEach((button) => {
    button.addEventListener("click", () => {
      const size = Number(button.dataset.preset);
      widthInput.value = String(size);
      heightInput.value = String(size);
      pushUndo();
      resizeCanvasPreserving(size, size);
    });
  });

  hexInput.addEventListener("change", () => {
    const color = normalizeHex(hexInput.value);
    if (!color) {
      setColor(state.color);
      setStatus("颜色格式无效，请输入 #RRGGBB 或 TRANSPARENT");
      return;
    }
    setColor(color);
  });
  hexInput.addEventListener("keydown", (event) => {
    if (event.key === "Enter") hexInput.blur();
  });
  colorInput.addEventListener("input", () => setColor(colorInput.value));

  $("savePalette").addEventListener("click", () => {
    if (isTransparent(state.color)) {
      setStatus("透明色不能加入常用色");
      return;
    }
    if (state.custom.includes(state.color)) {
      setStatus("当前色已在常用色里");
      return;
    }
    state.custom = [state.color, ...state.custom].slice(0, 16);
    storeJson(STORAGE_KEY, state.custom);
    renderPalette();
    setStatus("已加入常用色：" + state.color.toUpperCase());
  });

  gridCanvas.addEventListener("pointerdown", handlePointerDown);
  gridCanvas.addEventListener("pointermove", handlePointerMove);
  gridCanvas.addEventListener("pointerup", handlePointerUp);
  gridCanvas.addEventListener("pointercancel", handlePointerUp);
  gridCanvas.addEventListener("pointerleave", handlePointerLeave);
  gridCanvas.addEventListener("contextmenu", (event) => event.preventDefault());

  window.addEventListener("resize", () => {
    // 只调整可见画布容器，不改用户选定的格子大小。
    drawAll();
  });

  document.addEventListener("keydown", (event) => {
    const tag = (event.target && event.target.tagName) || "";
    if (/^(INPUT|TEXTAREA|SELECT)$/.test(tag)) return;
    const key = event.key.toLowerCase();
    if ((event.ctrlKey || event.metaKey) && key === "z") {
      event.preventDefault();
      event.shiftKey ? redo() : undo();
      return;
    }
    if ((event.ctrlKey || event.metaKey) && key === "y") {
      event.preventDefault();
      redo();
      return;
    }
    const shortcut = { b: "brush", e: "eraser", g: "fill", i: "pick" }[key];
    if (shortcut) {
      const button = document.querySelector(`[data-tool="${shortcut}"]`);
      if (button) button.click();
    }
  });

  // ---------------------------------------------------------------- boot
  renderPalette();
  setColor(state.color);
  resizeCanvasElement();
  drawAll();
  requestAnimationFrame(() => fitCanvas(false));
  setStatus("就绪：左键绘制，右键擦除");
})();
