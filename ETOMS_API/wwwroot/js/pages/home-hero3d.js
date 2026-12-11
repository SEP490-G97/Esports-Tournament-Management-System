// Hiệu ứng 3D cho hero trang chủ: rồng (model /models/dragon.glb, Three.js) bay lượn, hạt lửa theo đuôi,
// sao nền, camera lắc theo chuột, ô thống kê nghiêng 3D. (10/12: bỏ rồng dựng tay từ hình học cơ bản.)
// Tự tắt khi: không có WebGL, người dùng bật "giảm chuyển động", hoặc hero cuộn khỏi màn hình.

// ===== Ô thống kê nghiêng theo chuột (không cần WebGL) =====
(function () {
    var grid = document.getElementById('hero-stats');
    if (!grid || !window.matchMedia || window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    if (window.matchMedia('(hover: none)').matches) return;
    var tiles = grid.querySelectorAll('.stat-tile');
    grid.addEventListener('mousemove', function (e) {
        tiles.forEach(function (t) {
            var r = t.getBoundingClientRect();
            var dx = (e.clientX - (r.left + r.width / 2)) / r.width;
            var dy = (e.clientY - (r.top + r.height / 2)) / r.height;
            t.style.transform = 'perspective(700px) rotateX(' + (-dy * 10).toFixed(2) + 'deg) rotateY(' + (dx * 12).toFixed(2) + 'deg) translateZ(8px)';
        });
    });
    grid.addEventListener('mouseleave', function () {
        tiles.forEach(function (t) { t.style.transform = ''; });
    });
})();

// ===== Rồng bay 3D =====
(function () {
    var hero = document.getElementById('heroCarousel');
    var canvas = document.getElementById('hero-3d');
    if (!hero || !canvas || typeof THREE === 'undefined') return;
    if (window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;

    var renderer;
    try {
        renderer = new THREE.WebGLRenderer({ canvas: canvas, alpha: true, antialias: true, powerPreference: 'high-performance' });
    } catch (e) { return; }
    renderer.outputEncoding = THREE.sRGBEncoding;
    renderer.setClearColor(0x000000, 0);

    var isMobile = window.innerWidth < 720;
    var PARTICLES = isMobile ? 160 : 380;
    var STARS = isMobile ? 220 : 520;

    var scene = new THREE.Scene();
    var camera = new THREE.PerspectiveCamera(42, 2, 0.1, 100);
    camera.position.set(0, 0.4, 13);
    var camTarget = new THREE.Vector3(0, 0.3, 0);

    // --- Ánh sáng ---
    scene.add(new THREE.AmbientLight(0x6b7bb0, 0.7));
    var sun = new THREE.DirectionalLight(0x5f7dff, 0.9);
    sun.position.set(-6, 8, 6);
    scene.add(sun);
    var rim = new THREE.PointLight(0x4fd4ff, 1.1, 24);
    rim.position.set(7, -3, 3);
    scene.add(rim);
    var headLight = new THREE.PointLight(0xffc96b, 1.3, 7);
    scene.add(headLight);

    // --- Texture quầng sáng (canvas 2D) ---
    function glowTexture() {
        var c = document.createElement('canvas');
        c.width = c.height = 64;
        var g = c.getContext('2d');
        var grad = g.createRadialGradient(32, 32, 0, 32, 32, 32);
        grad.addColorStop(0, 'rgba(255,255,255,1)');
        grad.addColorStop(0.35, 'rgba(255,255,255,.55)');
        grad.addColorStop(1, 'rgba(255,255,255,0)');
        g.fillStyle = grad;
        g.fillRect(0, 0, 64, 64);
        var t = new THREE.CanvasTexture(c);
        return t;
    }
    var glowTex = glowTexture();

    // --- Đường bay: vòng ∞ nghiêng, trải rộng toàn hero ---
    // Quỹ đạo tính theo khung hero tỉ lệ ~2.7:1 (camera z=13, fov 42): bổ nhào từ dải trên (phía xa) xuống
    // lượn quanh ô thống kê bên phải (gần camera), vòng ra mép phải rồi bay ngược về theo dải trên cùng.
    // Nửa trái dưới (tiêu đề, nút) để trống. Khung hẹp hơn thì co trục x để rồng vẫn nằm trong hình.
    var basePoints = [
        [-4.2, 5.5, -4.0],
        [1.4, 3.1, 0.0],
        [6.7, 0.7, 1.5],
        [10.4, -1.8, 0.5],
        [14.8, 0.9, -2.0],
        [14.3, 5.5, -5.0],
        [4.3, 6.9, -7.5],
        [-12.3, 6.1, -8.0]
    ];
    var path = null, pathScale = 0;
    function buildPath(aspect) {
        var xs = Math.min(1, aspect / 2.6);
        if (Math.abs(xs - pathScale) < 0.03 && path) return;
        pathScale = xs;
        path = new THREE.CatmullRomCurve3(basePoints.map(function (p) {
            return new THREE.Vector3(p[0] * xs, p[1] * (0.85 + 0.15 * xs), p[2]);
        }), true, 'catmullrom', 0.55);
    }
    buildPath(2.7);
    var headHalo = new THREE.Sprite(new THREE.SpriteMaterial({ map: glowTex, color: 0xffcf6e, transparent: true, opacity: 0.32, blending: THREE.AdditiveBlending, depthWrite: false }));
    headHalo.scale.setScalar(3.2);
    headHalo.visible = false;   // chỉ hiện cùng rồng (sau khi nạp xong model)
    scene.add(headHalo);

    // --- Model rồng thật (.glb) nếu có: canvas data-model="/models/dragon.glb". 10/12: bỏ rồng dựng tay (hiện lúc đang tải rồi biến mất) — chỉ còn rồng model, nạp xong thì bật ra mượt.
    // data-forward: trục mặt trước của model (z | -z | x | -x), data-size: chiều dài mong muốn (đơn vị cảnh).
    var modelPivot = null, mixer = null, modelBack = new THREE.Vector3();
    (function loadModel() {
        var url = canvas.getAttribute('data-model');
        if (!url || typeof THREE.GLTFLoader === 'undefined') return;
        fetch(url, { method: 'HEAD' }).then(function (res) {
            if (!res.ok) return;
            var loader = new THREE.GLTFLoader();
            if (typeof THREE.DRACOLoader !== 'undefined')
                loader.setDRACOLoader(new THREE.DRACOLoader().setDecoderPath('https://cdn.jsdelivr.net/npm/three@0.128.0/examples/js/libs/draco/'));
            loader.load(url, function (gltf) {
                var model = gltf.scene;
                var box = new THREE.Box3().setFromObject(model);
                var size = box.getSize(new THREE.Vector3());
                var target = parseFloat(canvas.getAttribute('data-size')) || 5;
                model.scale.setScalar(target / Math.max(size.x, size.y, size.z));
                box.setFromObject(model);
                model.position.sub(box.getCenter(new THREE.Vector3()));
                var inner = new THREE.Group();
                inner.add(model);
                switch ((canvas.getAttribute('data-forward') || 'z').toLowerCase()) {
                    case '-z': inner.rotation.y = Math.PI; break;
                    case 'x': inner.rotation.y = -Math.PI / 2; break;
                    case '-x': inner.rotation.y = Math.PI / 2; break;
                }
                modelPivot = new THREE.Group();
                modelPivot.add(inner);
                scene.add(modelPivot);
                if (gltf.animations && gltf.animations.length) {
                    mixer = new THREE.AnimationMixer(model);
                    var clip = gltf.animations.find(function (a) { return /fly|idle|flap/i.test(a.name); }) || gltf.animations[0];
                    mixer.clipAction(clip).play();
                }
                headHalo.visible = true;
                if (window.gsap) {   // rồng "bật" ra: phóng to từ một điểm, quầng sáng hiện dần
                    window.gsap.fromTo(modelPivot.scale, { x: 0.01, y: 0.01, z: 0.01 }, { x: 1, y: 1, z: 1, duration: 1.3, ease: 'back.out(1.7)' });
                    window.gsap.from(headHalo.scale, { x: 0.01, y: 0.01, duration: 1.1, ease: 'power3.out' });
                }
            }, undefined, function () { /* lỗi nạp model: không có rồng, chỉ còn sao nền */ });
        }).catch(function () { /* không có file: không có rồng */ });
    })();

    // --- Hạt lửa theo thân/đuôi ---
    var pGeo = new THREE.BufferGeometry();
    var pPos = new Float32Array(PARTICLES * 3), pCol = new Float32Array(PARTICLES * 3);
    var pVel = new Float32Array(PARTICLES * 3), pLife = new Float32Array(PARTICLES), pMax = new Float32Array(PARTICLES);
    for (var p = 0; p < PARTICLES; p++) { pLife[p] = -Math.random() * 2; pPos[p * 3 + 1] = -100; }
    pGeo.setAttribute('position', new THREE.BufferAttribute(pPos, 3));
    pGeo.setAttribute('color', new THREE.BufferAttribute(pCol, 3));
    var pMat = new THREE.PointsMaterial({ size: 0.17, map: glowTex, transparent: true, depthWrite: false, blending: THREE.AdditiveBlending, vertexColors: true, sizeAttenuation: true });
    scene.add(new THREE.Points(pGeo, pMat));
    var emberA = new THREE.Color(0xffd27a), emberB = new THREE.Color(0x7fb3ff);

    // --- Sao nền trôi chậm ---
    var sGeo = new THREE.BufferGeometry();
    var sPos = new Float32Array(STARS * 3);
    for (var s = 0; s < STARS; s++) {
        sPos[s * 3] = (Math.random() - 0.5) * 36;
        sPos[s * 3 + 1] = (Math.random() - 0.5) * 16;
        sPos[s * 3 + 2] = -4 - Math.random() * 14;
    }
    sGeo.setAttribute('position', new THREE.BufferAttribute(sPos, 3));
    var sMat = new THREE.PointsMaterial({ size: 0.07, color: 0x9db0ff, map: glowTex, transparent: true, opacity: 0.75, depthWrite: false, blending: THREE.AdditiveBlending });
    var stars = new THREE.Points(sGeo, sMat);
    scene.add(stars);

    // --- Chế độ sáng: bớt cộng sáng để không bị trắng xóa ---
    function applyTheme() {
        var light = document.documentElement.getAttribute('data-theme') === 'light';
        sMat.opacity = light ? 0.35 : 0.75;
        sMat.color.set(light ? 0x3f5ff5 : 0x9db0ff);
        pMat.blending = light ? THREE.NormalBlending : THREE.AdditiveBlending;
        pMat.needsUpdate = true;
        headHalo.material.opacity = light ? 0.18 : 0.32;
        scene.children.forEach(function (c) { if (c.isAmbientLight) c.intensity = light ? 1.1 : 0.7; });
    }
    applyTheme();
    if ('MutationObserver' in window)
        new MutationObserver(applyTheme).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });

    // --- Kích thước ---
    function resize() {
        var w = hero.clientWidth, h = hero.clientHeight;
        if (!w || !h) return;
        renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, isMobile ? 1.25 : 1.75));
        renderer.setSize(w, h, false);
        camera.aspect = w / h;
        camera.fov = w / h < 1.1 ? 58 : 42;
        camera.updateProjectionMatrix();
        buildPath(w / h);
    }
    resize();
    if ('ResizeObserver' in window) new ResizeObserver(resize).observe(hero); else window.addEventListener('resize', resize);

    // --- Chuột: camera lắc nhẹ; rồng bay theo con trỏ, đứng yên lâu thì rồng "nghịch" lượn vòng quanh ---
    // Ba chế độ: PATH (không có chuột: bay theo quỹ đạo), FOLLOW (chuột đang di: lượn cạnh con trỏ, lùi ra sau
    // để không che chữ), PLAY (chuột đứng yên > IDLE_PLAY giây: vòng quanh con trỏ, nhào lộn xoay thân).
    var mouse = { x: 0, y: 0 }, mouseIn = false, lastMove = -99;
    var IDLE_PLAY = 2.2;
    var ndc = new THREE.Vector2(), ray = new THREE.Raycaster(), plane = new THREE.Plane(new THREE.Vector3(0, 0, 1), 0);
    var cursorW = new THREE.Vector3(4, 1, 0);
    hero.addEventListener('pointermove', function (e) {
        if (e.pointerType && e.pointerType !== 'mouse') return;   // cảm ứng: giữ quỹ đạo, không đuổi theo ngón tay
        var r = hero.getBoundingClientRect();
        mouse.x = ((e.clientX - r.left) / r.width - 0.5) * 2;
        mouse.y = ((e.clientY - r.top) / r.height - 0.5) * 2;
        mouseIn = true;
        lastMove = clock.elapsedTime;
    });
    hero.addEventListener('mouseleave', function () { mouse.x = 0; mouse.y = 0; mouseIn = false; });

    // --- Vòng vẽ ---
    var clock = new THREE.Clock();
    var t = 0, running = false, raf = 0;
    var tmp = new THREE.Vector3(), ahead = new THREE.Vector3();
    var goal = new THREE.Vector3(), prevPos = new THREE.Vector3(), vel = new THREE.Vector3(), faceDir = new THREE.Vector3(1, 0, 0);
    var placed = false, mode = 'path', playStart = 0, roll = 0, rollFrom = -1, emitBoost = 1;

    function setMode(m, time) {
        if (m === mode) return;
        mode = m;
        if (m === 'play') {
            playStart = time; rollFrom = time + 0.6;   // vào chế độ nghịch: nhào lộn ngay một vòng
            if (window.gsap) window.gsap.fromTo(headHalo.scale, { x: 3.2, y: 3.2 }, { x: 5.2, y: 5.2, duration: 0.35, ease: 'power2.out', yoyo: true, repeat: 1 });
        }
    }

    function frame() {
        if (!running) return;
        raf = requestAnimationFrame(frame);
        var dt = Math.min(clock.getDelta(), 0.05);
        var time = clock.elapsedTime;
        t = (t + dt * 0.052) % 1;

        if (modelPivot) {
            // Điểm chuột trên mặt phẳng z = 0 (hệ toạ độ cảnh)
            if (mouseIn) {
                ndc.set(mouse.x, -mouse.y);
                ray.setFromCamera(ndc, camera);
                ray.ray.intersectPlane(plane, cursorW);
            }
            var idle = time - lastMove;
            setMode(!mouseIn ? 'path' : (idle > IDLE_PLAY ? 'play' : 'follow'), time);

            var k, vmax;
            if (mode === 'path') {
                path.getPointAt(t, goal);
                goal.y += Math.sin(time * 2.2) * 0.25;
                k = 3.2; vmax = 9;
            } else if (mode === 'follow') {
                // Lượn cạnh con trỏ (phía trong hero), lùi ra sau một chút; nhấp nhô nhẹ
                var side = cursorW.x > 0 ? -1 : 1;
                goal.set(cursorW.x + side * 1.5, cursorW.y + 0.7 + Math.sin(time * 2.6) * 0.3, -1.6 + Math.sin(time * 1.3) * 0.4);
                k = 2.4; vmax = 11;
            } else {
                // Nghịch: vòng quanh con trỏ theo hình số 8 có chiều sâu, nhanh dần rồi ổn định
                var a = (time - playStart) * (1.9 + Math.min(time - playStart, 3) * 0.12);
                goal.set(cursorW.x + Math.cos(a) * 2.5, cursorW.y + Math.sin(a * 2) * 1.0 + 0.3, Math.sin(a) * 2.2 - 0.6);
                k = 4.5; vmax = 14;
                if (time > rollFrom + 3.6) rollFrom = time;   // cứ ~3,6 s lại xoay thân một vòng
            }

            if (!placed) { path.getPointAt(t, modelPivot.position); placed = true; }
            prevPos.copy(modelPivot.position);
            // Lò xo mũ: đuổi theo đích mượt, giới hạn tốc độ để không giật khi đổi chế độ
            tmp.copy(goal).sub(modelPivot.position).multiplyScalar(1 - Math.exp(-dt * k));
            var step = vmax * dt;
            if (tmp.length() > step) tmp.setLength(step);
            modelPivot.position.add(tmp);
            vel.copy(modelPivot.position).sub(prevPos).divideScalar(Math.max(dt, 1e-4));

            // Hướng mặt: theo vận tốc; gần như đứng yên thì quay đầu nhìn về con trỏ (tò mò)
            var speed = vel.length();
            if (speed > 0.6) ahead.copy(vel).normalize();
            else if (mode !== 'path') ahead.copy(cursorW).sub(modelPivot.position).normalize();
            else ahead.copy(faceDir);
            faceDir.lerp(ahead, 1 - Math.exp(-dt * 5)).normalize();
            ahead.copy(modelPivot.position).add(faceDir);
            modelPivot.lookAt(ahead);

            // Xoay thân (barrel roll) trong chế độ nghịch, nghiêng theo cua ở các chế độ khác
            var rollT = (time - rollFrom) / 0.9;
            if (mode === 'play' && rollT >= 0 && rollT <= 1) roll = (1 - Math.pow(1 - rollT, 3)) * Math.PI * 2;
            else {
                roll = Math.atan2(Math.sin(roll), Math.cos(roll));   // đưa về [-π, π] sau mỗi vòng nhào lộn
                roll += (THREE.MathUtils.clamp(-vel.x * 0.06, -0.5, 0.5) - roll) * (1 - Math.exp(-dt * 4));
            }
            modelPivot.rotateZ(roll);

            emitBoost = mode === 'play' ? 1.8 : 1;
            if (mixer) mixer.update(dt * (mode === 'play' ? 1.6 : mode === 'follow' ? 1.2 : 1));
            modelPivot.getWorldDirection(modelBack).multiplyScalar(-1);
        }
        if (modelPivot) {
            headLight.position.copy(modelPivot.position);
            headHalo.position.copy(modelPivot.position);
        }
        headLight.intensity = modelPivot ? 1.2 + Math.sin(time * 5) * 0.3 : 0;
        headHalo.material.opacity = (document.documentElement.getAttribute('data-theme') === 'light' ? 0.18 : 0.3) + Math.sin(time * 5) * 0.05;

        // Hạt lửa
        for (var p = 0; p < PARTICLES; p++) {
            var o = p * 3;
            pLife[p] -= dt * emitBoost;
            if (pLife[p] <= 0) {
                if (!modelPivot) { pCol[o] = pCol[o + 1] = pCol[o + 2] = 0; continue; }   // chưa có rồng: chưa phun lửa
                var spread = 0.9;
                tmp.copy(modelPivot.position).addScaledVector(modelBack, Math.random() * 2.5);
                pPos[o] = tmp.x + (Math.random() - 0.5) * spread;
                pPos[o + 1] = tmp.y + (Math.random() - 0.5) * spread;
                pPos[o + 2] = tmp.z + (Math.random() - 0.5) * spread;
                pVel[o] = (Math.random() - 0.5) * 0.35;
                pVel[o + 1] = 0.25 + Math.random() * 0.45;
                pVel[o + 2] = (Math.random() - 0.5) * 0.35;
                pMax[p] = pLife[p] = 0.8 + Math.random() * 1.3;
            } else {
                pPos[o] += pVel[o] * dt;
                pPos[o + 1] += pVel[o + 1] * dt;
                pPos[o + 2] += pVel[o + 2] * dt;
                pVel[o + 1] -= 0.12 * dt;
            }
            var f = Math.max(pLife[p] / pMax[p], 0);
            var c = (p % 5 === 0) ? emberB : emberA;
            pCol[o] = c.r * f; pCol[o + 1] = c.g * f; pCol[o + 2] = c.b * f;
        }
        pGeo.attributes.position.needsUpdate = true;
        pGeo.attributes.color.needsUpdate = true;

        stars.rotation.y = time * 0.012;
        stars.position.x = mouse.x * -0.6;

        camera.position.x += (mouse.x * 1.4 - camera.position.x) * 0.045;
        camera.position.y += (0.4 - mouse.y * 0.7 - camera.position.y) * 0.045;
        camera.lookAt(camTarget);

        renderer.render(scene, camera);
    }

    function start() { if (running) return; running = true; clock.start(); frame(); }
    function stop() { running = false; if (raf) cancelAnimationFrame(raf); raf = 0; }

    var visible = true;
    if ('IntersectionObserver' in window) {
        new IntersectionObserver(function (es) {
            visible = es[0].isIntersecting;
            if (visible && !document.hidden) start(); else stop();
        }, { threshold: 0.05 }).observe(hero);
    } else start();
    document.addEventListener('visibilitychange', function () { if (document.hidden) stop(); else if (visible) start(); });
    hero.classList.add('hero-3d-on');
})();
