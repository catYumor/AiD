(() => {
  "use strict";

  const $ = (id) => document.getElementById(id);
  const drawer = $("drawer");
  const campTabs = $("campTabs");
  const charList = $("charList");
  const searchInput = $("searchInput");
  const charTitle = $("charTitle");
  const charMeta = $("charMeta");
  const canvas = $("sourceCanvas");
  const canvasWrap = $("canvasWrap");
  const cropBox = $("cropBox");
  const cropLabel = $("cropLabel");
  const previews = $("previews");
  const statusText = $("statusText");
  const cropFileLabel = $("cropFileLabel");
  const saveState = $("saveState");
  const saveBtn = $("saveBtn");
  const undoBtn = $("undoBtn");
  const resetBtn = $("resetBtn");

  const SPECIAL_BP = new Set(["女王蜂", "牙医"]);
  const state = {
    data: null,
    camp: null,
    key: null,
    character: null,
    image: null,
    alpha: null,
    defaultCrop: null,
    crop: null,
    cutExpandPx: 0,
    saved: false,
    dirty: false,
    history: [],
    scale: 1,
    canvasOffX: 0,
    canvasOffY: 0,
    loadingToken: 0,
    drag: null,
    autoTimer: null,
    saveSeq: 0,
    saveChain: Promise.resolve(),
  };

  const clamp = (v, lo, hi) => Math.max(lo, Math.min(hi, v));

  function setStatus(text, tone = "") {
    statusText.textContent = text;
    statusText.style.color = tone === "ok" ? "var(--green)" : tone === "warn" ? "var(--amber)" : "var(--faint)";
  }

  function setSaveState(text, cls = "") {
    saveState.textContent = text;
    saveState.className = "save-state " + cls;
  }

  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, (m) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[m]));
  }

  function cropPx(x, y, w, h) {
    return { x: Math.round(x), y: Math.round(y), w: Math.max(1, Math.round(w)), h: Math.max(1, Math.round(h)) };
  }

  function normalizedCrop(crop) {
    const img = state.image;
    return {
      x: clamp(crop.x / img.naturalWidth, 0, 1),
      y: clamp(crop.y / img.naturalHeight, 0, 1),
      w: clamp(crop.w / img.naturalWidth, 0.001, 1),
      h: clamp(crop.h / img.naturalHeight, 0.001, 1),
    };
  }

  function cropFromNormalized(n) {
    const img = state.image;
    const x = clamp(n.x * img.naturalWidth, 0, img.naturalWidth - 1);
    const y = clamp(n.y * img.naturalHeight, 0, img.naturalHeight - 1);
    const w = clamp(n.w * img.naturalWidth, 1, img.naturalWidth - x);
    const h = clamp(n.h * img.naturalHeight, 1, img.naturalHeight - y);
    return cropPx(x, y, w, h);
  }

  function computeAlphaBounds(img) {
    const c = document.createElement("canvas");
    c.width = img.naturalWidth;
    c.height = img.naturalHeight;
    const ctx = c.getContext("2d", { willReadFrequently: true });
    ctx.drawImage(img, 0, 0);
    const data = ctx.getImageData(0, 0, c.width, c.height).data;
    let minX = c.width, minY = c.height, maxX = -1, maxY = -1;
    for (let y = 0; y < c.height; y++) {
      const row = y * c.width * 4;
      for (let x = 0; x < c.width; x++) {
        if (data[row + x * 4 + 3] < 8) continue;
        if (x < minX) minX = x;
        if (x > maxX) maxX = x;
        if (y < minY) minY = y;
        if (y > maxY) maxY = y;
      }
    }
    if (maxX < minX || maxY < minY) return { x: 0, y: 0, w: c.width, h: c.height };
    return { x: minX, y: minY, w: maxX - minX + 1, h: maxY - minY + 1 };
  }

  async function loadData() {
    const res = await fetch("/api/data", { cache: "no-store" });
    if (!res.ok) throw new Error("读取数据失败：" + res.status);
    state.data = await res.json();
    $("dataDirLabel").textContent = state.data.dataDir || "";
    $("dataDirLabel").title = state.data.dataDir || "";
    cropFileLabel.textContent = "裁切文件：" + (state.data.cropFile || "");
    cropFileLabel.title = state.data.cropFile || "";
    renderCampTabs();
    const firstCamp = state.data.camps && state.data.camps[0];
    if (firstCamp) selectCamp(firstCamp.id);
    else setStatus("没有可用角色");
  }

  function renderCampTabs() {
    campTabs.innerHTML = "";
    for (const camp of state.data.camps) {
      const btn = document.createElement("button");
      btn.className = "camp-tab" + (state.camp === camp.id ? " active" : "");
      btn.innerHTML = `${camp.label}<span class="tiny">${camp.characters.length}</span>`;
      btn.addEventListener("click", () => selectCamp(camp.id));
      campTabs.appendChild(btn);
    }
  }

  function currentCamp() {
    return state.data.camps.find((c) => c.id === state.camp) || null;
  }

  function selectCamp(campId) {
    if (!state.data || state.camp === campId) return;
    state.camp = campId;
    state.key = null;
    state.character = null;
    state.image = null;
    state.history = [];
    updateUndo();
    renderCampTabs();
    renderCharacterList();
    const list = filteredCharacters();
    if (list.length) selectCharacter(list[0].key);
    else {
      charTitle.textContent = "本阵营没有角色";
      charMeta.textContent = "";
      previews.innerHTML = '<div class="empty-note">没有可预览的立绘。</div>';
      canvas.width = 1; canvas.height = 1;
      cropBox.style.display = "none";
    }
  }

  function filteredCharacters() {
    const camp = currentCamp();
    if (!camp) return [];
    const q = (searchInput.value || "").trim().toLowerCase();
    return camp.characters.filter((c) => !q || c.name.toLowerCase().includes(q));
  }

  function renderCharacterList() {
    charList.innerHTML = "";
    const list = filteredCharacters();
    $("charCount").textContent = `${list.length} / ${currentCamp()?.characters.length || 0}`;
    for (const character of list) {
      const btn = document.createElement("button");
      btn.className = "char-item" + (state.key === character.key ? " selected" : "");
      btn.innerHTML = `<span class="name">${escapeHtml(character.name)}</span><span class="badge">${state.data.crops && state.data.crops[character.key] ? "已裁" : ""}</span>`;
      btn.addEventListener("click", () => selectCharacter(character.key));
      charList.appendChild(btn);
    }
    if (!list.length) charList.innerHTML = '<div class="empty-note">没有匹配的角色</div>';
  }

  async function selectCharacter(key) {
    const camp = currentCamp();
    if (!camp) return;
    const character = camp.characters.find((c) => c.key === key);
    if (!character) return;
    if (state.autoTimer) { clearTimeout(state.autoTimer); state.autoTimer = null; }
    const token = ++state.loadingToken;
    state.key = key;
    state.character = character;
    state.image = null;
    state.cutExpandPx = 0;
    state.saved = false;
    state.dirty = false;
    state.history = [];
    $("cutExpand").value = "0";
    updateUndo();
    renderCharacterList();
    charTitle.textContent = character.name;
    charMeta.textContent = `${camp.label} · ${key} · 正在读取源图…`;
    setStatus("正在读取源图…");
    setSaveState("");
    saveBtn.disabled = true;
    resetBtn.disabled = true;

    const img = new Image();
    img.crossOrigin = "anonymous";
    img.onload = () => {
      if (token !== state.loadingToken) return;
      try {
        state.image = img;
        state.alpha = computeAlphaBounds(img);
        state.defaultCrop = cropPx(state.alpha.x, state.alpha.y, state.alpha.w,
          Math.ceil(state.alpha.h * camp.ratio));
        const saved = state.data.crops ? state.data.crops[key] : null;
        if (saved) {
          state.crop = cropFromNormalized(saved);
          state.cutExpandPx = Math.max(0, Number(saved.cutExpandPx) || 0);
          state.saved = true;
        } else {
          state.crop = { ...state.defaultCrop };
          state.cutExpandPx = 0;
          state.saved = false;
        }
        $("cutExpand").value = state.cutExpandPx;
        const special = state.camp === "hun" && SPECIAL_BP.has(character.name);
        charMeta.textContent = `${camp.label} · 源图 ${img.naturalWidth}×${img.naturalHeight} · alpha 内容 ${state.alpha.w}×${state.alpha.h} · 默认比例 ${camp.ratio}` +
          (special ? " · BP 主面板目标默认 0.50 + 填高" : "");
        saveBtn.disabled = false;
        resetBtn.disabled = false;
        updateUndo();
        setSaveState(state.saved ? "已有手动裁切" : "使用默认裁切", state.saved ? "saved" : "");
        layoutEditor();
        updateCropUi();
        renderPreviews();
        setStatus("拖拽裁切框调整；修改后自动保存", "");
      } catch (err) {
        setStatus("计算透明包围盒失败：" + err.message, "warn");
      }
    };
    img.onerror = () => {
      if (token !== state.loadingToken) return;
      setStatus("源图读取失败：" + character.url, "warn");
      charMeta.textContent = "源图读取失败";
    };
    img.src = character.url;
  }

  function layoutEditor() {
    if (!state.image) return;
    const wrapRect = canvasWrap.getBoundingClientRect();
    const availW = Math.max(120, wrapRect.width - 24);
    const availH = Math.max(120, wrapRect.height - 24);
    const scale = Math.min(availW / state.image.naturalWidth, availH / state.image.naturalHeight);
    state.scale = scale;
    canvas.width = state.image.naturalWidth;
    canvas.height = state.image.naturalHeight;
    canvas.style.width = (state.image.naturalWidth * scale) + "px";
    canvas.style.height = (state.image.naturalHeight * scale) + "px";
    const ctx = canvas.getContext("2d");
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(state.image, 0, 0);
    requestAnimationFrame(() => {
      if (!state.image) return;
      const cRect = canvas.getBoundingClientRect();
      const wRect = canvasWrap.getBoundingClientRect();
      state.canvasOffX = cRect.left - wRect.left;
      state.canvasOffY = cRect.top - wRect.top;
      updateCropUi();
    });
  }

  function updateCropUi() {
    if (!state.crop || !state.image) {
      cropBox.style.display = "none";
      return;
    }
    const c = state.crop;
    cropBox.style.display = "block";
    cropBox.style.left = (state.canvasOffX + c.x * state.scale) + "px";
    cropBox.style.top = (state.canvasOffY + c.y * state.scale) + "px";
    cropBox.style.width = Math.max(8, c.w * state.scale) + "px";
    cropBox.style.height = Math.max(8, c.h * state.scale) + "px";
    cropLabel.textContent = `${c.w} × ${c.h} px`;
    $("cropX").value = c.x;
    $("cropY").value = c.y;
    $("cropW").value = c.w;
    $("cropH").value = c.h;
    $("cutExpand").value = state.cutExpandPx;
  }

  function cutCrop() {
    if (!state.crop || !state.image) return state.crop;
    const pad = Math.max(0, state.cutExpandPx || 0);
    if (!pad) return state.crop;
    const left = Math.max(0, state.crop.x - pad);
    const right = Math.min(state.image.naturalWidth, state.crop.x + state.crop.w + pad);
    return { x: left, y: state.crop.y, w: Math.max(1, right - left), h: state.crop.h };
  }

  function pushHistory() {
    if (!state.crop) return;
    state.history.push({ crop: { ...state.crop }, cutExpandPx: state.cutExpandPx });
    if (state.history.length > 80) state.history.shift();
    updateUndo();
  }

  function updateUndo() {
    undoBtn.disabled = state.history.length === 0;
    undoBtn.title = state.history.length ? `可撤销 ${state.history.length} 步` : "没有可撤销的修改";
  }

  function setCrop(next, { recordHistory = true, autoSave = true } = {}) {
    if (!state.image) return;
    if (recordHistory) pushHistory();
    const cw = Math.max(4, Math.round(next.w));
    const ch = Math.max(4, Math.round(next.h));
    const x = clamp(Math.round(next.x), 0, state.image.naturalWidth - cw);
    const y = clamp(Math.round(next.y), 0, state.image.naturalHeight - ch);
    state.crop = { x, y, w: cw, h: ch };
    state.dirty = true;
    setSaveState("未保存修改", "dirty");
    updateCropUi();
    renderPreviews();
    if (autoSave) scheduleAutoSave();
  }

  function beginDrag(event, action) {
    if (!state.image || !state.crop) return;
    event.preventDefault();
    event.stopPropagation();
    pushHistory();
    cropBox.setPointerCapture(event.pointerId);
    state.drag = {
      action,
      pointerId: event.pointerId,
      startX: event.clientX,
      startY: event.clientY,
      orig: { ...state.crop },
    };
  }

  function onDragMove(event) {
    if (!state.drag || !state.image) return;
    const d = state.drag;
    const dx = (event.clientX - d.startX) / state.scale;
    const dy = (event.clientY - d.startY) / state.scale;
    const o = d.orig;
    let left = o.x, top = o.y, right = o.x + o.w, bottom = o.y + o.h;
    if (d.action === "move") {
      left += dx; right += dx; top += dy; bottom += dy;
    } else {
      if (d.action.includes("w")) left += dx;
      if (d.action.includes("e")) right += dx;
      if (d.action.includes("n")) top += dy;
      if (d.action.includes("s")) bottom += dy;
    }
    const minSize = 6;
    if (right - left < minSize) { if (d.action.includes("w")) left = right - minSize; else right = left + minSize; }
    if (bottom - top < minSize) { if (d.action.includes("n")) top = bottom - minSize; else bottom = top + minSize; }
    left = clamp(left, 0, state.image.naturalWidth - minSize);
    top = clamp(top, 0, state.image.naturalHeight - minSize);
    right = clamp(right, left + minSize, state.image.naturalWidth);
    bottom = clamp(bottom, top + minSize, state.image.naturalHeight);
    state.crop = { x: Math.round(left), y: Math.round(top), w: Math.round(right - left), h: Math.round(bottom - top) };
    state.dirty = true;
    setSaveState("未保存修改", "dirty");
    updateCropUi();
    renderPreviews();
    scheduleAutoSave();
  }

  function endDrag(event) {
    if (!state.drag) return;
    try { cropBox.releasePointerCapture(state.drag.pointerId); } catch { }
    state.drag = null;
    if (state.dirty) {
      setStatus("调整完成，正在自动保存…", "");
      scheduleAutoSave(80);
    }
  }

  function bindCropInteractions() {
    cropBox.addEventListener("pointerdown", (e) => {
      const target = e.target.closest("[data-handle]");
      beginDrag(e, target ? target.dataset.handle : "move");
    });
    cropBox.addEventListener("pointermove", onDragMove);
    cropBox.addEventListener("pointerup", endDrag);
    cropBox.addEventListener("pointercancel", endDrag);
    $("cutExpand").addEventListener("change", () => {
      const value = Math.max(0, Math.min(999, Math.round(Number($("cutExpand").value) || 0)));
      if (value === state.cutExpandPx) return;
      pushHistory();
      state.cutExpandPx = value;
      state.dirty = true;
      setSaveState("未保存修改", "dirty");
      renderPreviews();
      setStatus("转场左右扩边已修改，自动保存中…", "");
      scheduleAutoSave();
    });
    for (const id of ["cropX", "cropY", "cropW", "cropH"]) {
      $(id).addEventListener("change", () => {
        const next = {
          x: Number($("cropX").value), y: Number($("cropY").value),
          w: Number($("cropW").value), h: Number($("cropH").value),
        };
        if (Object.values(next).every(Number.isFinite)) setCrop(next);
      });
    }
  }

  function scheduleAutoSave(delay = 300) {
    if (state.autoTimer) clearTimeout(state.autoTimer);
    state.autoTimer = setTimeout(() => {
      state.autoTimer = null;
      persistCrop(state.crop, false);
    }, delay);
  }

  function persistCrop(crop, remove) {
    if (!state.image || !state.key) return Promise.resolve();
    const key = state.key;
    const seq = ++state.saveSeq;
    const payload = remove ? null : { ...normalizedCrop(crop), cutExpandPx: state.cutExpandPx };
    state.saveChain = state.saveChain
      .then(() => fetch("/api/save", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ key, crop: payload }),
      }))
      .then(async (res) => {
        const body = await res.json();
        if (!res.ok || !body.ok) throw new Error(body.error || res.statusText);
        if (key !== state.key) return;
        state.data.crops = body.crops || state.data.crops || {};
        if (remove) {
          delete state.data.crops[key];
          state.saved = false;
        } else {
          state.data.crops[key] = payload;
          state.saved = true;
        }
        state.dirty = false;
        if (seq === state.saveSeq) {
          setSaveState(remove ? "已恢复默认" : "已自动保存", "saved");
          setStatus(remove ? "已恢复默认裁切并移除覆盖" : "已自动保存到 " + (body.cropFile || "portrait-crops.json"), "ok");
          renderCharacterList();
        }
      })
      .catch((err) => {
        if (key === state.key) setStatus("自动保存失败：" + err.message, "warn");
      });
    return state.saveChain;
  }

  async function saveCrop() {
    if (!state.image || !state.crop) return;
    setStatus("保存中…");
    await persistCrop(state.crop, false);
  }

  async function undo() {
    if (!state.history.length || !state.image) return;
    const previous = state.history.pop();
    state.crop = { ...previous.crop };
    state.cutExpandPx = Math.max(0, previous.cutExpandPx || 0);
    state.dirty = true;
    updateUndo();
    updateCropUi();
    renderPreviews();
    setStatus("已撤销，正在自动保存…", "");
    await persistCrop(state.crop, false);
  }

  async function resetCrop() {
    if (!state.image) return;
    pushHistory();
    state.crop = { ...state.defaultCrop };
    state.cutExpandPx = 0;
    state.dirty = true;
    state.saved = false;
    $("cutExpand").value = "0";
    updateCropUi();
    renderPreviews();
    setStatus("已恢复默认，正在自动保存…", "");
    await persistCrop(state.crop, true);
  }

  // ------------------------------------------------------------ 控件示意预览
  function canvasOf(w, h, draw) {
    const c = document.createElement("canvas");
    c.width = Math.max(1, Math.round(w));
    c.height = Math.max(1, Math.round(h));
    const ctx = c.getContext("2d");
    draw(ctx, c.width, c.height);
    return c;
  }

  function rr(ctx, x, y, w, h, r) {
    r = Math.min(r, w / 2, h / 2);
    ctx.beginPath();
    ctx.moveTo(x + r, y);
    ctx.arcTo(x + w, y, x + w, y + h, r);
    ctx.arcTo(x + w, y + h, x, y + h, r);
    ctx.arcTo(x, y + h, x, y, r);
    ctx.arcTo(x, y, x + w, y, r);
    ctx.closePath();
  }

  function drawPortrait(ctx, x, y, w, h, mode, active, label, cropOverride, fillBackdrop) {
    ctx.save();
    ctx.beginPath();
    ctx.rect(x, y, w, h);
    ctx.clip();
    const g = ctx.createLinearGradient(0, y, 0, y + h);
    g.addColorStop(0, active ? "#152434" : "#0d1218");
    g.addColorStop(1, active ? "#213b58" : "#151d27");
    ctx.fillStyle = g;
    ctx.fillRect(x, y, w, h);
    if (active && state.image && (cropOverride || state.crop)) {
      const c = cropOverride || state.crop;
      // BP 主面板：和 AiD 一样用同图模糊铺底，避免左右固定空白。
      if (fillBackdrop) {
        ctx.save();
        ctx.beginPath();
        ctx.rect(x, y, w, h);
        ctx.clip();
        const cover = Math.max(w / c.w, h / c.h);
        const bw = c.w * cover, bh = c.h * cover;
        ctx.globalAlpha = 0.55;
        ctx.filter = "blur(10px)";
        ctx.drawImage(state.image, c.x, c.y, c.w, c.h,
          x + (w - bw) / 2, y + (h - bh) / 2, bw, bh);
        ctx.filter = "none";
        ctx.globalAlpha = 1;
        ctx.fillStyle = "rgba(6, 10, 16, .70)";
        ctx.fillRect(x, y, w, h);
        ctx.restore();
      }
      const scale = mode === "fill" ? h / c.h : Math.min(w / c.w, h / c.h);
      const dw = c.w * scale, dh = c.h * scale;
      const dx = x + (w - dw) / 2;
      const dy = mode === "fill" ? y : y + h - dh;
      ctx.drawImage(state.image, c.x, c.y, c.w, c.h, dx, dy, dw, dh);
    } else {
      ctx.fillStyle = "rgba(130, 155, 180, .28)";
      ctx.font = `${Math.max(10, Math.min(18, w / 8))}px "Microsoft YaHei UI", sans-serif`;
      ctx.textAlign = "center";
      ctx.textBaseline = "middle";
      ctx.fillText(label || "空位", x + w / 2, y + h / 2);
    }
    ctx.restore();
    ctx.strokeStyle = active ? "#67c6ff" : "rgba(120, 145, 170, .35)";
    ctx.lineWidth = active ? Math.max(2, w / 80) : 1;
    if (active) ctx.setLineDash([7, 5]);
    ctx.strokeRect(x + 1, y + 1, w - 2, h - 2);
    ctx.setLineDash([]);
  }

  function label(ctx, text, x, y, size, color = "#9fb0c2", align = "left") {
    ctx.font = `${size}px "Microsoft YaHei UI", sans-serif`;
    ctx.fillStyle = color;
    ctx.textAlign = align;
    ctx.textBaseline = "top";
    ctx.fillText(text, x, y);
  }

  function bpPreview() {
    return canvasOf(1920, 320, (ctx, w, h) => {
      ctx.fillStyle = "#0b0f14";
      ctx.fillRect(0, 0, w, h);
      label(ctx, "BP 主面板 · 底部立绘区（实际控件示意）", 18, 12, 20, "#dbe8f5");
      label(ctx, "当前选中的立绘用蓝色虚线标出", 18, 38, 15, "#6f8194");

      const slots = [
        { x: 0, y: 62, w: 186, h: 220, active: state.camp === "sur", label: "求生 pick #1" },
        { x: 186, y: 62, w: 186, h: 220, active: false, label: "求生 pick #2" },
        { x: 372, y: 62, w: 186, h: 220, active: false, label: "求生 pick #3" },
        { x: 558, y: 62, w: 186, h: 220, active: false, label: "求生 pick #4" },
        { x: 744, y: 62, w: 406, h: 220, active: false, label: "比分带" },
        { x: 1150, y: 62, w: 770, h: 220, active: state.camp === "hun", label: "监管 pick",
          mode: state.character && SPECIAL_BP.has(state.character.name) ? "fill" : "uniform" },
      ];
      for (const slot of slots) drawPortrait(ctx, slot.x, slot.y, slot.w, slot.h, slot.mode || "uniform", slot.active, slot.label, null, slot.active);
      label(ctx, "BP 主面板立绘区 · 求生 186×220 / 监管 770×220 · 内容底边贴框", 18, 294, 14, "#8296aa");
    });
  }

  function cutPreviewSurvivor() {
    return canvasOf(1920, 1080, (ctx, w, h) => {
      ctx.fillStyle = "#080b0f";
      ctx.fillRect(0, 0, w, h);
      ctx.fillStyle = "#1d5f89";
      ctx.fillRect(0, 0, 960, 147);
      ctx.fillStyle = "#8d3331";
      ctx.fillRect(960, 0, 960, 147);
      label(ctx, "示例战队 A", 34, 28, 46, "#071019");
      label(ctx, "示例战队 B", 1460, 28, 46, "#071019");
      label(ctx, "转场页 · 4 求生卡 + 监管卡（实际控件示意）", 18, 158, 20, "#dbe8f5");

      const cards = [
        { x: 1, y: 147, w: 477, h: 485, active: true, label: "求生 #1" },
        { x: 481, y: 147, w: 477, h: 485, active: false, label: "求生 #2" },
        { x: 1, y: 632, w: 477, h: 448, active: false, label: "求生 #3" },
        { x: 481, y: 632, w: 477, h: 448, active: false, label: "求生 #4" },
      ];
      for (const card of cards) {
        const ph = card.h - 72;
        drawPortrait(ctx, card.x, card.y, card.w, ph, "uniform", card.active, card.label,
          card.active ? cutCrop() : null);
        ctx.fillStyle = "#000";
        ctx.fillRect(card.x, card.y + ph, card.w, 72);
        label(ctx, card.active ? "当前立绘 · " + (state.character ? state.character.name : "") : card.label, card.x + 18, card.y + ph + 18, 24, "#fff");
        label(ctx, `${card.w}×${ph}`, card.x + card.w - 18, card.y + ph + 20, 18, "#b8cadb", "right");
      }
      drawPortrait(ctx, 962, 147, 958, 861, "uniform", false, "监管卡（另一阵营）");
      ctx.fillStyle = "#000";
      ctx.fillRect(962, 1008, 958, 72);
      label(ctx, "监管立绘区 958×861", 980, 1028, 24, "#fff");
      label(ctx, "转场卡立绘：求生 #1/#2 477×413 · #3/#4 477×376 · 监管 958×861；Uniform + 贴底", 18, 1050, 14, "#8296aa");
    });
  }

  function cutPreviewHunter() {
    return canvasOf(1920, 1080, (ctx, w, h) => {
      ctx.fillStyle = "#080b0f";
      ctx.fillRect(0, 0, w, h);
      ctx.fillStyle = "#1d5f89";
      ctx.fillRect(0, 0, 960, 147);
      ctx.fillStyle = "#8d3331";
      ctx.fillRect(960, 0, 960, 147);
      label(ctx, "示例战队 A", 34, 28, 46, "#071019");
      label(ctx, "示例战队 B", 1460, 28, 46, "#071019");
      label(ctx, "转场页 · 监管大卡（实际控件示意）", 18, 158, 20, "#dbe8f5");

      for (let i = 0; i < 4; i++) {
        const card = i < 2 ? { x: 1 + i * 480, y: 147, w: 477, h: 485 } : { x: 1 + (i - 2) * 480, y: 632, w: 477, h: 448 };
        const ph = card.h - 72;
        drawPortrait(ctx, card.x, card.y, card.w, ph, "uniform", false, `求生 #${i + 1}`);
        ctx.fillStyle = "#000";
        ctx.fillRect(card.x, card.y + ph, card.w, 72);
        label(ctx, `求生 #${i + 1} · ${card.w}×${ph}`, card.x + 18, card.y + ph + 18, 22, "#fff");
      }
      drawPortrait(ctx, 962, 147, 958, 861, "uniform", true, "监管卡", cutCrop());
      ctx.fillStyle = "#000";
      ctx.fillRect(962, 1008, 958, 72);
      label(ctx, "当前监管立绘 · " + (state.character ? state.character.name : ""), 980, 1028, 24, "#fff");
      label(ctx, "监管立绘区 958×861 · Uniform + 贴底", 980, 1052, 16, "#b8cadb");
    });
  }

  function overviewPreview() {
    return canvasOf(1200, 200, (ctx, w, h) => {
      ctx.fillStyle = "#000";
      ctx.fillRect(0, 0, w, h);
      ctx.fillStyle = "#b98a3f";
      ctx.fillRect(0, 0, 176, 200);
      ctx.fillStyle = "#b98a3f";
      ctx.fillRect(1024, 0, 176, 200);
      label(ctx, "队伍 A", 20, 76, 30, "#0a0e12");
      label(ctx, "队伍 B", 1070, 76, 30, "#0a0e12");
      ctx.fillStyle = "#111";
      ctx.fillRect(176, 8, 848, 56);
      label(ctx, "第 N 局 上半局", 520, 16, 22, "#fff", "center");
      label(ctx, "赛后数据 · 4 求生卡 + 比分 + 监管卡（控件示意）", 186, 70, 14, "#8296aa");
      for (let i = 0; i < 4; i++) {
        drawPortrait(ctx, 176 + i * 85.5, 66, 85.5, 134, "fill", state.camp === "sur" && i === 0, `求生${i + 1}`);
      }
      ctx.fillStyle = "#101820";
      ctx.fillRect(518, 66, 167, 134);
      label(ctx, "0 : 0", 601, 112, 30, "#fff", "center");
      drawPortrait(ctx, 685, 66, 339, 134, "fill", state.camp === "hun", "监管");
      label(ctx, "赛后数据：求生 4×85.5×134 · 监管 339×134 · fillFrameHeight（高=框高）", 186, 178, 12, "#8296aa");
    });
  }

  function previewCard(title, sub, canvasEl, note) {
    const div = document.createElement("div");
    div.className = "preview-card";
    div.innerHTML = `<div class="preview-head"><strong>${title}</strong><span>${sub} · 点击放大</span></div>
      <div class="preview-canvas-wrap"></div><div class="preview-note-inline">${note || ""}</div>`;
    const wrap = div.querySelector(".preview-canvas-wrap");
    wrap.appendChild(canvasEl);
    wrap.title = "点击放大";
    wrap.addEventListener("click", () => openPreviewModal(title, canvasEl));
    return div;
  }

  function openPreviewModal(title, sourceCanvas) {
    const modal = $("previewModal");
    const body = $("modalBody");
    body.innerHTML = "";
    const copy = sourceCanvas.cloneNode(true);
    // cloneNode 不复制 canvas 位图，重画一次。
    copy.width = sourceCanvas.width;
    copy.height = sourceCanvas.height;
    copy.getContext("2d").drawImage(sourceCanvas, 0, 0);
    body.appendChild(copy);
    $("modalTitle").textContent = title + " · 放大";
    modal.classList.add("open");
    modal.setAttribute("aria-hidden", "false");
  }

  function closePreviewModal() {
    const modal = $("previewModal");
    modal.classList.remove("open");
    modal.setAttribute("aria-hidden", "true");
    $("modalBody").innerHTML = "";
  }

  function renderPreviews() {
    previews.innerHTML = "";
    if (!state.image || !state.crop) {
      previews.innerHTML = '<div class="empty-note">选择一个角色后显示预览。</div>';
      return;
    }
    const frag = document.createDocumentFragment();
    const camp = state.camp;
    if (camp === "sur") {
      frag.appendChild(previewCard("BP 主面板", "当前放在求生 pick 槽", bpPreview(),
        "蓝虚线 = 当前立绘实际显示区域；预览是控件示意，尺寸 186×220。"));
      frag.appendChild(previewCard("转场页 · 求生", "当前放在求生 #1 卡", cutPreviewSurvivor(),
        `转场卡立绘区：求生 #1/#2 477×413、#3/#4 477×376；裁切左右各扩 ${state.cutExpandPx}px；Uniform + 底边贴框。`));
      frag.appendChild(previewCard("赛后数据", "当前放在第 1 个求生卡", overviewPreview(),
        "赛后数据求生卡 85.5×134，fillFrameHeight；超出卡片宽度的部分由卡片裁掉。"));
    } else {
      frag.appendChild(previewCard("BP 主面板", "当前放在监管 pick 槽", bpPreview(),
        "蓝虚线 = 当前立绘实际显示区域；监管 pick 槽 770×220；女王蜂 / 牙医默认 0.50 + 填高。"));
      frag.appendChild(previewCard("转场页 · 监管", "当前放在监管大卡", cutPreviewHunter(),
        `转场监管立绘区 958×861；裁切左右各扩 ${state.cutExpandPx}px；Uniform + 底边贴框。`));
      frag.appendChild(previewCard("赛后数据", "当前放在监管卡", overviewPreview(),
        "赛后数据监管卡 339×134，fillFrameHeight。"));
    }
    previews.appendChild(frag);
    $("previewHint").textContent = camp === "sur" ? "只显示求生者出现立绘的位置" : "只显示监管者出现立绘的位置";
  }

  function toggleDrawer(collapsed) {
    drawer.classList.toggle("collapsed", collapsed);
    $("collapseBtn").textContent = collapsed ? "›" : "‹";
    requestAnimationFrame(() => { if (state.image) layoutEditor(); });
  }

  $("collapseBtn").addEventListener("click", () => toggleDrawer(true));
  $("expandBtn").addEventListener("click", () => toggleDrawer(false));
  $("modalClose").addEventListener("click", closePreviewModal);
  $("previewModal").addEventListener("click", (e) => {
    if (e.target === $("previewModal")) closePreviewModal();
  });
  window.addEventListener("keydown", (e) => {
    if (e.key === "Escape") closePreviewModal();
  });
  saveBtn.addEventListener("click", saveCrop);
  undoBtn.addEventListener("click", undo);
  resetBtn.addEventListener("click", resetCrop);
  searchInput.addEventListener("input", () => {
    renderCharacterList();
    const list = filteredCharacters();
    if (list.length && !list.some((c) => c.key === state.key)) selectCharacter(list[0].key);
  });
  window.addEventListener("keydown", (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "z") {
      e.preventDefault();
      undo();
    }
  });
  window.addEventListener("resize", () => { if (state.image) layoutEditor(); });
  if (window.ResizeObserver) {
    new ResizeObserver(() => { if (state.image) layoutEditor(); }).observe(canvasWrap);
  }
  bindCropInteractions();
  updateUndo();

  loadData().catch((err) => {
    setStatus("加载失败：" + err.message, "warn");
    charTitle.textContent = "加载失败";
    charMeta.textContent = "请确认已通过 server.ps1 启动本地服务";
  });
})();
