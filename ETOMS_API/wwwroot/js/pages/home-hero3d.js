// Hiệu ứng 3D cho hero trang chủ: đấu trường 3D (sân khấu, cúp, nhánh đấu phát sáng) + rồng (model /models/dragon.glb, Three.js) bay lượn, hạt lửa theo đuôi,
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

// ===== Đấu trường + rồng bay 3D =====
// Màn mở đầu (js/intro.js) đang che trang: chờ nó đóng rồi mới dựng cảnh, để luồng chính dành cho màn mở đầu.
(function (init) {
    if (document.documentElement.classList.contains("intro-on")) {
        var go = function () { window.removeEventListener("etoms:intro-done", go); whenIdle(init, 600); };
        window.addEventListener("etoms:intro-done", go);
    } else whenIdle(init, 1200);
    // Tối ưu 12/12: dựng cảnh 3D lúc trình duyệt rảnh (sau khi chữ, số liệu, danh sách đã hiện) để trang không khựng lúc tải
    function whenIdle(fn, timeout) {
        if (window.requestIdleCallback) window.requestIdleCallback(function () { fn(); }, { timeout: timeout });
        else setTimeout(fn, 200);
    }
})(function () {
    var hero = document.getElementById('heroCarousel');
    var canvas = document.getElementById('hero-3d');
    if (!hero || !canvas || !window.HeroStage || typeof THREE === 'undefined') return;
    // "Giảm chuyển động": chỉ vẽ một khung tĩnh (cúp + nhánh đấu), không rồng, không vòng lặp.
    var still = !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches);

    var renderer;
    try {
        renderer = new THREE.WebGLRenderer({ canvas: canvas, alpha: true, antialias: (window.devicePixelRatio || 1) < 1.5, powerPreference: 'high-performance' });
    } catch (e) { return; }
    renderer.outputEncoding = THREE.sRGBEncoding;
    renderer.setClearColor(0x000000, 0);

    var isMobile = window.innerWidth < 720;
    // Chất lượng tự điều chỉnh: máy không giữ nổi ~40 khung hình/giây thì hạ độ phân giải vẽ (tối thiểu 60%)
    var quality = 1, perfAcc = 0, perfN = 0, perfWarm = 60;
    var PARTICLES = isMobile ? 120 : 240;
    var STARS = isMobile ? 110 : 200;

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
            return new THREE.Vector3(p[0] * xs * 1.35, p[1] * 1.2 * (0.85 + 0.15 * xs), p[2] * 0.5 - 8);   // luôn ở phía sau cúp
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
    function loadModel() {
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
    }
    // Rồng (giải nén model + biên dịch shader khá nặng) nạp sau khi đấu trường đã chạy và trình duyệt rảnh
    if (!still) setTimeout(function () {
        if (window.requestIdleCallback) window.requestIdleCallback(loadModel, { timeout: 2500 }); else loadModel();
    }, 900);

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

    // ===== Sân khấu 3D: vòng sáng, bệ, cúp vô địch, nhánh đấu hologram hai bên cúp. Khán đài, dàn đèn nằm trong ảnh nền. =====
    var arena = (function buildArena() {
        var g = new THREE.Group();
        scene.add(g);

        // Tối ưu 12/12: kim loại dùng matcap (ảnh cầu ánh kim vẽ bằng canvas) thay cho PMREM + MeshStandard —
        // shader nhẹ nhất, không phải dựng bản đồ phản chiếu lúc mở trang (trước đây làm trang khựng ~0,4 giây).
        function matcap(stops, rim) {
            var c = document.createElement('canvas'); c.width = c.height = 256;
            var m = c.getContext('2d');
            var gr = m.createRadialGradient(98, 84, 6, 128, 128, 128);
            stops.forEach(function (s) { gr.addColorStop(s[0], s[1]); });
            m.fillStyle = gr; m.fillRect(0, 0, 256, 256);
            if (rim) {   // viền sáng phía dưới phải (ánh đèn xanh hắt lên)
                var r2 = m.createRadialGradient(190, 200, 0, 190, 200, 90);
                r2.addColorStop(0, rim); r2.addColorStop(1, 'rgba(0,0,0,0)');
                m.fillStyle = r2; m.fillRect(0, 0, 256, 256);
            }
            var t = new THREE.CanvasTexture(c); t.encoding = THREE.sRGBEncoding;
            return t;
        }
        var mcGold = matcap([[0, '#fff6d0'], [0.12, '#ffd765'], [0.38, '#e6a321'], [0.66, '#8f560a'], [0.88, '#3d2204'], [1, '#170c01']], 'rgba(66,217,245,.35)');
        // Vệt "đèn studio" trên ảnh cầu ánh kim: mặt vát của cúp có mảng sáng / tối rõ thay vì một màu vàng phẳng
        (function (c) {
            var m = c.getContext('2d');
            [[70, 60, 22, 74, 0.5, 'rgba(255,252,232,.95)'], [168, 96, 10, 80, 0.35, 'rgba(255,226,140,.75)'], [128, 176, 88, 9, -0.2, 'rgba(60,30,2,.6)'], [205, 170, 12, 58, 0.5, 'rgba(120,225,255,.55)']].forEach(function (b) {
                m.save(); m.filter = 'blur(6px)'; m.translate(b[0], b[1]); m.rotate(b[4]); m.fillStyle = b[5];
                m.beginPath(); m.ellipse(0, 0, b[2], b[3], 0, 0, Math.PI * 2); m.fill(); m.restore();
            });
            mcGold.needsUpdate = true;
        })(mcGold.image);
        var mcDark = matcap([[0, '#5f7299'], [0.3, '#26324f'], [0.7, '#111a2e'], [1, '#05080f']], 'rgba(66,217,245,.45)');
        var mcGem = matcap([[0, '#ffffff'], [0.3, '#9ff0ff'], [0.7, '#1aa8d8'], [1, '#063a52']]);

        function add(o) { g.add(o); return o; }
        function glowMat(color, op) { return new THREE.MeshBasicMaterial({ color: color, transparent: true, opacity: op, blending: THREE.AdditiveBlending, depthWrite: false, side: THREE.DoubleSide }); }

        // --- Sàn: vòng sáng đồng tâm + vòng đứt quãng xoay ngược nhau + quầng sáng mặt sàn ---
        var floor = add(new THREE.Group());
        var rings = [];
        [[1.9, 0.05, 0x42d9f5, 0.9], [2.7, 0.022, 0x7fb3ff, 0.4], [3.8, 0.04, 0x42d9f5, 0.45], [5.4, 0.02, 0x3478f6, 0.35], [7.4, 0.03, 0x42d9f5, 0.2]].forEach(function (d, i) {
            var m = new THREE.Mesh(new THREE.RingGeometry(d[0], d[0] + d[1], 128), glowMat(d[2], d[3]));
            m.rotation.x = -Math.PI / 2; floor.add(m); rings.push(m);
        });
        for (var k = 0; k < 2; k++) {   // vòng đứt quãng
            var dash = new THREE.Group();
            for (var s = 0; s < 18; s++) {
                var arc = new THREE.Mesh(new THREE.RingGeometry(3.15 + k * 1.35, 3.24 + k * 1.35, 12, 1, (s / 18) * Math.PI * 2, Math.PI / 30), glowMat(k ? 0x3478f6 : 0x42d9f5, 0.6));
                dash.add(arc);
            }
            dash.rotation.x = -Math.PI / 2; floor.add(dash); rings.push(dash);
        }
        var floorGlow = new THREE.Sprite(new THREE.SpriteMaterial({ map: glowTex, color: 0x1f7fff, transparent: true, opacity: 0.5, blending: THREE.AdditiveBlending, depthWrite: false }));
        floorGlow.scale.set(13, 3.2, 1); floorGlow.position.y = 0.05; floor.add(floorGlow);

        // --- Bệ ba tầng kim loại tối, mép phát sáng ---
        var darkMetal = new THREE.MeshMatcapMaterial({ matcap: mcDark });
        var tiers = [[1.55, 0.2], [1.22, 0.2], [0.92, 0.2]], yy = 0;
        tiers.forEach(function (t) {
            var c = add(new THREE.Mesh(new THREE.CylinderGeometry(t[0], t[0] + 0.06, t[1], 64), darkMetal));
            c.position.y = yy + t[1] / 2;
            var edge = add(new THREE.Mesh(new THREE.TorusGeometry(t[0], 0.018, 6, 96), glowMat(0x42d9f5, 0.95)));
            edge.rotation.x = Math.PI / 2; edge.position.y = yy + t[1];
            yy += t[1];
        });

        // --- Cúp vô địch (17/12): thân vát cạnh, vương miện sáu cánh vàng ôm viên pha lê cyan lơ lửng ---
        var gold = new THREE.MeshMatcapMaterial({ matcap: mcGold });
        var goldFlat = new THREE.MeshMatcapMaterial({ matcap: mcGold, flatShading: true });
        // Phản chiếu đổi dần theo vị trí trên mặt phẳng (matcap thường cho cả mặt một màu)
        goldFlat.onBeforeCompile = function (sh) {
            sh.fragmentShader = sh.fragmentShader.replace('* 0.495 + 0.5;', '* 0.43 + 0.5 + vec2(sin(vViewPosition.x * 1.9 + vViewPosition.y * 0.8), sin(vViewPosition.y * 1.5)) * 0.065;');
        };
        var trophy = add(new THREE.Group());
        trophy.position.y = yy;
        trophy.scale.setScalar(1.12);
        function lathe(pts, seg, mat) { var m = new THREE.Mesh(new THREE.LatheGeometry(pts.map(function (p) { return new THREE.Vector2(p[0], p[1]); }), seg), mat); trophy.add(m); return m; }
        lathe([[0, 0], [0.66, 0], [0.7, 0.1], [0.52, 0.2], [0.34, 0.3], [0.2, 0.5], [0.15, 0.8], [0.17, 0.98]], 12, goldFlat);           // đế + chân
        lathe([[0, 0.94], [0.27, 1.0], [0.3, 1.08], [0.22, 1.16], [0, 1.18]], 32, gold);                                                  // nút thắt
        lathe([[0.16, 1.14], [0.36, 1.3], [0.58, 1.62], [0.7, 2.02], [0.74, 2.3], [0.66, 2.3], [0.5, 1.75], [0, 1.6]], 12, goldFlat);     // bầu cúp
        [[0.7, 0.05, 0.028], [0.735, 2.3, 0.032], [0.6, 1.64, 0.018]].forEach(function (b) {
            var rim = new THREE.Mesh(new THREE.TorusGeometry(b[0], b[2], 10, 72), gold);
            rim.rotation.x = Math.PI / 2; rim.position.y = b[1]; trophy.add(rim);
        });
        var blade = new THREE.Shape();   // một cánh: gốc bám thân, vươn ra ngoài rồi nhọn lên
        [[0.52, 1.56], [0.9, 1.8], [1.2, 2.2], [1.42, 2.78], [1.5, 3.5], [1.22, 2.98], [1.08, 2.72], [1.1, 2.98], [0.92, 2.6], [0.76, 2.2], [0.64, 1.86]]
            .forEach(function (p, i) { blade[i ? 'lineTo' : 'moveTo'](p[0], p[1]); });
        var bladeGeo = new THREE.ExtrudeGeometry(blade, { depth: 0.07, bevelEnabled: true, bevelThickness: 0.045, bevelSize: 0.035, bevelSegments: 1, steps: 1 });
        bladeGeo.translate(0, 0, -0.035);
        for (var bl = 0; bl < 6; bl++) {
            var bm = new THREE.Mesh(bladeGeo, goldFlat);
            bm.rotation.y = bl * Math.PI / 3;
            if (bl % 2) { bm.scale.set(0.86, 0.8, 1); bm.position.y = 0.32; }   // xen kẽ cánh cao / cánh thấp
            trophy.add(bm);
        }
        var gem = new THREE.Mesh(new THREE.OctahedronGeometry(0.34, 0), new THREE.MeshMatcapMaterial({ matcap: mcGem, flatShading: true }));
        gem.scale.y = 1.55; gem.position.y = 2.95; trophy.add(gem);
        var gemGlow = new THREE.Sprite(new THREE.SpriteMaterial({ map: glowTex, color: 0x42d9f5, transparent: true, opacity: 0.55, blending: THREE.AdditiveBlending, depthWrite: false }));
        gemGlow.scale.setScalar(1.9); gemGlow.position.y = 2.95; trophy.add(gemGlow);

        // --- Vòng hologram: dải mảnh chia đốt + một vệt sáng chạy quanh (vẽ bằng shader, mỗi vòng một lần vẽ) ---
        // band = true: dải đứng như vành đai (nhìn ngang vẫn thấy); false: vòng phẳng quay mặt ra trước.
        function holoRing(radius, width, color, seg, opacity, band) {
            var m = new THREE.ShaderMaterial({
                transparent: true, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide,
                uniforms: { uColor: { value: new THREE.Color(color) }, uT: { value: 0 }, uOp: { value: opacity }, uSeg: { value: seg }, uIn: { value: radius - width }, uW: { value: width * 2 } },
                vertexShader: 'uniform float uIn,uW; varying vec2 p; void main(){ p = ' + (band ? 'vec2(uv.x, uv.y)' : 'position.xy') + '; gl_Position = projectionMatrix*modelViewMatrix*vec4(position,1.0); }',
                fragmentShader: 'uniform vec3 uColor; uniform float uT,uOp,uSeg,uIn,uW; varying vec2 p;' +
                    'void main(){ ' + (band ? 'float a = p.x, r = p.y;' : 'float a = atan(p.y,p.x)/6.2831853+0.5, r = (length(p)-uIn)/uW;') +
                    ' float e = smoothstep(0.0,0.3,r)*(1.0-smoothstep(0.7,1.0,r)), g = fract(a*uSeg);' +
                    ' float s = uSeg > 0.5 ? smoothstep(0.0,0.06,g)*(1.0-smoothstep(0.66,0.72,g)) : 0.0;' +
                    ' float q = fract(a-uT), c = pow(q,7.0)*(1.0-smoothstep(0.965,1.0,q));' +   // vệt sáng: đầu sáng, đuôi mờ dần
                    ' gl_FragColor = vec4(uColor*(1.0+c), e*(s*0.42+c)*uOp); }'
            });
            return new THREE.Mesh(band ? new THREE.CylinderGeometry(radius, radius, width * 2, 128, 1, true) : new THREE.RingGeometry(radius - width, radius + width, 128), m);
        }
        // Hai vành nghiêng ngược nhau quay chậm quanh thân cúp (đi qua cả phía trước lẫn phía sau cúp)
        var orbits = [[1.5, 0.034, 0x67e3f5, 9, 0.95, 1.42, 0.2, 0.16, 0.05], [1.74, 0.022, 0x7fb0ff, 28, 0.8, 1.2, 0.12, -0.2, -0.035]].map(function (d) {
            var tilt = add(new THREE.Group()), r = holoRing(d[0], d[1], d[2], d[3], d[4], true);
            tilt.position.y = yy + d[5]; tilt.rotation.set(d[6], 0, d[7]); tilt.add(r);
            return { ring: r, speed: d[8], tilt: tilt, base: d[7] };
        });
        // Vệt sáng chạy trên cổng vòng tròn của nền số 1 (đúng chỗ vòng LED trong ảnh); nền khác thì mờ đi
        var portal = holoRing(5.4, 0.16, 0x8df2ff, 0, 0), portalSlide = hero.querySelector('.hs-1');
        scene.add(portal);

        // --- Xung năng lượng cyan: vài luồng hẹp chạy chậm từ chân bệ ra mặt sàn + một gợn tròn rất nhẹ ---
        var flowMat = new THREE.ShaderMaterial({
            transparent: true, depthWrite: false, blending: THREE.AdditiveBlending,
            uniforms: { uT: { value: 0 } },
            vertexShader: 'varying vec2 p; void main(){ p = position.xy; gl_Position = projectionMatrix*modelViewMatrix*vec4(position,1.0); }',
            fragmentShader: 'uniform float uT; varying vec2 p;' +
                'void main(){ float r = length(p), k = atan(p.y,p.x)/6.2831853*12.0+0.5, id = floor(k);' +
                ' float lane = smoothstep(0.035,0.0,abs(fract(k)-0.5)*r*0.5236);' +   // bề ngang luồng không đổi theo khoảng cách
                ' float h = fract(sin(id*12.9898)*43758.5453), q = fract(r*0.13-uT*0.16-h);' +
                ' float flow = lane*(pow(q,10.0)*0.9+0.05);' +
                ' float w = fract(r*0.16-uT*0.1), wave = pow(w,26.0)*0.22;' +
                ' float fade = smoothstep(1.7,2.3,r)*smoothstep(8.2,4.5,r);' +
                ' gl_FragColor = vec4(vec3(0.26,0.85,0.96),(flow+wave)*fade); }'
        });
        var flow = new THREE.Mesh(new THREE.CircleGeometry(8.2, 64), flowMat);
        flow.rotation.x = -Math.PI / 2; flow.position.y = 0.015; floor.add(flow);

        // --- 12/12: đèn chiếu thể tích mềm (mép tự mờ theo góc nhìn — không còn hình nón cạnh cứng) ---
        var beamMat = new THREE.ShaderMaterial({
            transparent: true, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide,
            uniforms: { uColor: { value: new THREE.Color(0x7fd8ff) }, uOpacity: { value: 0.2 } },
            vertexShader: 'varying vec3 vN; varying vec3 vV; varying float vY;' +
                'void main(){ vec4 mv = modelViewMatrix*vec4(position,1.0); vN = normalize(normalMatrix*normal); vV = normalize(-mv.xyz); vY = uv.y; gl_Position = projectionMatrix*mv; }',
            fragmentShader: 'uniform vec3 uColor; uniform float uOpacity; varying vec3 vN; varying vec3 vV; varying float vY;' +
                'void main(){ float f = pow(abs(dot(normalize(vN), normalize(vV))), 2.2);' +
                ' float h = smoothstep(0.0, 0.35, 1.0 - vY) * smoothstep(1.0, 0.7, 1.0 - vY);' +
                ' gl_FragColor = vec4(uColor, f * h * uOpacity); }'
        });
        var beam = add(new THREE.Mesh(new THREE.CylinderGeometry(0.7, 1.5, 6.5, 64, 1, true), beamMat));
        beam.position.y = 3.3;   // cột sáng ôm cúp
        // --- Bốn luồng đèn sân khấu quét rất chậm phía sau cúp ---
        var sweeps = isMobile ? [] : [[-7.2, 0.2, 0x4b8dff], [-3.6, 0.1, 0x67e3f5], [3.6, -0.1, 0x67e3f5], [7.2, -0.2, 0x7a6bff]].map(function (d, i) {
            var piv = new THREE.Group(), m = beamMat.clone();
            m.uniforms.uColor.value = new THREE.Color(d[2]); m.uniforms.uOpacity.value = 0.1;
            var c = new THREE.Mesh(new THREE.CylinderGeometry(0.12, 1.25, 12, 40, 1, true), m);
            c.position.y = -6; piv.add(c); scene.add(piv);
            return { p: piv, m: m, x: d[0], tilt: d[1], ph: i * 1.7 };
        });
        // Quầng sáng cyan sau cúp (tách cúp khỏi nền) + bóng đổ tối dưới bệ (cúp "đặt" thật trên sân khấu)
        var rimGlow = new THREE.Sprite(new THREE.SpriteMaterial({ map: glowTex, color: 0x2f9dff, transparent: true, opacity: 0.45, blending: THREE.AdditiveBlending, depthWrite: false }));
        rimGlow.scale.set(5.2, 6.4, 1); rimGlow.position.set(0, yy + 1.7, -1.6); g.add(rimGlow);
        var shC = document.createElement('canvas'); shC.width = shC.height = 128;
        var shX = shC.getContext('2d'), shG = shX.createRadialGradient(64, 64, 0, 64, 64, 64);
        shG.addColorStop(0, 'rgba(0,0,0,.75)'); shG.addColorStop(0.6, 'rgba(0,0,0,.35)'); shG.addColorStop(1, 'rgba(0,0,0,0)');
        shX.fillStyle = shG; shX.fillRect(0, 0, 128, 128);
        var shadow = add(new THREE.Mesh(new THREE.PlaneGeometry(4.6, 4.6), new THREE.MeshBasicMaterial({ map: new THREE.CanvasTexture(shC), transparent: true, depthWrite: false })));
        shadow.rotation.x = -Math.PI / 2; shadow.position.y = 0.005;

        // --- Nhánh đấu hologram: hai nửa đối xứng (tứ kết → bán kết → chung kết) dồn về phía sau cúp ---
        // Toạ độ dựng: gốc 0 ở phía cúp, đi ra ngoài theo `side`; layout() đặt từng nửa vào đúng chỗ.
        var paths = [], holos = [], BW = 8.1;   // BW: bề ngang một nửa ở tỉ lệ 1
        var lineMats = [], boxMats = [];
        function bracket(side, color) {
            var grp = new THREE.Group(); scene.add(grp); holos.push({ g: grp, side: side });
            var pts = [], fills = [], W = 1.75, Hh = 1.02, gap = 2.75;
            function box(cx, cy) {
                var w = W / 2, h = Hh / 2;
                pts.push(cx - w, cy - h, 0, cx + w, cy - h, 0, cx + w, cy - h, 0, cx + w, cy + h, 0, cx + w, cy + h, 0, cx - w, cy + h, 0, cx - w, cy + h, 0, cx - w, cy - h, 0);
                fills.push(cx - w, cy - h, 0, cx + w, cy - h, 0, cx + w, cy + h, 0, cx - w, cy - h, 0, cx + w, cy + h, 0, cx - w, cy + h, 0);
            }
            var xs = side * (BW - W / 2), level = [1.5, 0.5, -0.5, -1.5].map(function (k) { return [xs, k * 2.35, [[xs, k * 2.35]]]; });
            level.forEach(function (n) { box(n[0], n[1]); });
            while (level.length > 1) {
                var next = [], nx = level[0][0] - side * gap;
                for (var j = 0; j < level.length; j += 2) {
                    var A = level[j], B = level[j + 1], my = (A[1] + B[1]) / 2, ex = A[0] - side * (W / 2), mx = ex - side * (gap - W) * 0.5, tx = nx + side * (W / 2);
                    pts.push(ex, A[1], 0, mx, A[1], 0, ex, B[1], 0, mx, B[1], 0, mx, A[1], 0, mx, B[1], 0, mx, my, 0, tx, my, 0);
                    box(nx, my);
                    next.push([nx, my, A[2].concat([[ex, A[1]], [mx, A[1]], [mx, my], [tx, my]])]);
                    paths.push({ g: grp, color: color, pts: B[2].concat([[ex, B[1]], [mx, B[1]], [mx, my], [tx, my], [0, 0]]) });
                }
                level = next;
            }
            pts.push(level[0][0] - side * (W / 2), 0, 0, 0, 0, 0);   // dồn về cúp
            paths.push({ g: grp, color: color, pts: level[0][2].concat([[0, 0]]) });
            function geo(a) { var b = new THREE.BufferGeometry(); b.setAttribute('position', new THREE.BufferAttribute(new Float32Array(a), 3)); return b; }
            var lm = new THREE.LineBasicMaterial({ color: color, transparent: true, opacity: 0.6, blending: THREE.AdditiveBlending, depthWrite: false });
            var bm = glowMat(color, 0.1);
            lineMats.push(lm); boxMats.push(bm);
            var ls = new THREE.LineSegments(geo(pts), lm); grp.add(ls);
            var ls2 = new THREE.LineSegments(ls.geometry, lm); ls2.position.set(0.03, 0.03, 0); grp.add(ls2);   // nét đôi: đậm hơn (WebGL chỉ vẽ nét 1px)
            grp.add(new THREE.Mesh(geo(fills), bm));
        }
        bracket(-1, 0x4b8dff);
        bracket(1, 0x42d9f5);
        // tín hiệu chạy: điểm sáng đi dọc một đường bất kỳ từ ngoài vào chung kết
        var pulses = [];
        for (var pI = 0; pI < (isMobile ? 4 : 9); pI++) {
            var sp = new THREE.Sprite(new THREE.SpriteMaterial({ map: glowTex, color: 0xffffff, transparent: true, opacity: 0, blending: THREE.AdditiveBlending, depthWrite: false }));
            sp.scale.setScalar(0.55); scene.add(sp);
            pulses.push({ s: sp, path: null, t: 0, len: 0, speed: 0, wait: Math.random() * 2.5 });
        }
        function plen(pp) { var L = 0; for (var u = 1; u < pp.length; u++) L += Math.hypot(pp[u][0] - pp[u - 1][0], pp[u][1] - pp[u - 1][1]); return L; }
        function pointAt(pp, d, out) {
            for (var u = 1; u < pp.length; u++) {
                var l = Math.hypot(pp[u][0] - pp[u - 1][0], pp[u][1] - pp[u - 1][1]);
                if (d <= l || u === pp.length - 1) { var r2 = l ? Math.min(d / l, 1) : 0; out.set(pp[u - 1][0] + (pp[u][0] - pp[u - 1][0]) * r2, pp[u - 1][1] + (pp[u][1] - pp[u - 1][1]) * r2, 0.02); return; }
                d -= l;
            }
        }

        function update(dt, time) {
            trophy.rotation.y += dt * 0.28;
            trophy.position.y = yy + 0.07 + Math.sin(time * 0.9) * 0.05;   // lơ lửng rất nhẹ trên bệ
            gem.rotation.y -= dt * 1.1; gem.position.y = 2.95 + Math.sin(time * 1.3) * 0.06;
            gemGlow.material.opacity = 0.42 + Math.sin(time * 0.9) * 0.1;
            rings.forEach(function (r, i) { r.rotation.z += dt * (i % 2 ? -0.06 : 0.04) * (i > 4 ? 2.5 : 1); });
            orbits.forEach(function (o, i) {
                o.ring.material.uniforms.uT.value = time * 0.07 * (i ? -1 : 1); o.ring.rotation.y = time * o.speed;
                o.tilt.rotation.z = o.base + Math.sin(time * 0.22 + i) * 0.07;
            });
            flowMat.uniforms.uT.value = time;
            portal.material.uniforms.uT.value = time * 0.085;
            var po = portal.material.uniforms.uOp;
            po.value += ((portalSlide && portalSlide.classList.contains('active') ? 0.75 : 0) - po.value) * Math.min(1, dt * 1.6);
            sweeps.forEach(function (w) {
                w.p.rotation.z = w.tilt + Math.sin(time * 0.16 + w.ph) * 0.13;
                w.m.uniforms.uOpacity.value = 0.085 + Math.sin(time * 0.35 + w.ph) * 0.03;
            });
            beamMat.uniforms.uOpacity.value = 0.2 + Math.sin(time * 0.5) * 0.03;
            rimGlow.material.opacity = 0.4 + Math.sin(time * 0.6) * 0.05;
            lineMats.forEach(function (m, i) { m.opacity = 0.55 + Math.sin(time * 0.7 + i * 1.6) * 0.12; });
            boxMats.forEach(function (m, i) { m.opacity = 0.1 + Math.sin(time * 0.7 + i * 1.6) * 0.04; });
            pulses.forEach(function (p) {
                if (!p.path) {
                    p.wait -= dt;
                    if (p.wait > 0) return;
                    var pick = paths[(Math.random() * paths.length) | 0];
                    pick.g.add(p.s); p.path = pick.pts; p.len = plen(pick.pts); p.t = 0; p.speed = 3 + Math.random() * 2.5;
                    p.s.material.color.set(pick.color);
                }
                p.t += dt * p.speed;
                pointAt(p.path, p.t, p.s.position);
                var fr = p.t / p.len;
                p.s.material.opacity = Math.min(1, fr * 6) * Math.min(1, (1 - fr) * 6) * 0.95;
                if (fr >= 1) { p.path = null; p.wait = 0.3 + Math.random() * 1.6; p.s.material.opacity = 0; }
            });
        }

        // Đặt cúp giữa cột sân khấu, hai nửa nhánh đấu hai bên cúp (HeroStage đo, đơn vị px → toạ độ cảnh theo độ sâu).
        var HZ = -10, anchor = new THREE.Vector3(), proj = new THREE.Vector3(), vw = 1, baseX = 0, shiftX = 0;
        function layout(w, h) {
            var s = HeroStage.info; vw = w;
            var tanH = Math.tan(camera.fov * Math.PI / 360);
            function unit(z) { return 2 * (13 - z) * tanH / h; }   // bao nhiêu đơn vị cảnh cho 1px ở độ sâu z
            function wx(px, z) { return (px - w / 2) * unit(z); }
            function wy(py, z) { return 0.4 - (13 - z) * (0.1 / 13) + (h / 2 - py) * unit(z); }
            var size = Math.min(1.72, s.w * unit(-3) / 4.2) * 0.9;   // 17/12: nhỏ lại 10% cho thoáng, nhường chỗ nhánh đấu
            g.scale.setScalar(size);
            g.position.set(wx(s.cx, -3), -4.75, -3);
            // Nhánh đấu: phần còn lại hai bên cúp; chỗ hẹp thì lấn nhẹ ra sau cúp, quá hẹp thì ẩn
            var inner = 1.75 * size / unit(-3), side = Math.min(s.w / 2 - inner - 4, h * 0.42);
            holos.forEach(function (o) {
                o.g.visible = side > 80;
                o.g.scale.setScalar(side * unit(HZ) / BW);
                o.g.position.set(wx(s.cx + o.side * inner, HZ), wy(h * 0.36, HZ), HZ);
            });
            // Cổng vòng tròn trong ảnh nền: cách bệ 9 đơn vị về sau, tâm cao 6,1 so với mặt sàn (arena.html)
            portal.position.set(wx(s.cx, -12), 1.35, -12);
            sweeps.forEach(function (w) { w.p.position.set(wx(s.cx, -8) + w.x, 8.4, -8); w.p.visible = s.wide; });
            anchor.set(wx(s.cx, -12), 0, -12);
            baseX = s.cx;
        }
        // Camera lắc theo chuột: ảnh nền (HTML) trôi cùng nhịp với cảnh ở cùng độ sâu.
        function parallax() {
            camera.updateMatrixWorld();
            proj.copy(anchor).project(camera);
            var dx = (proj.x + 1) / 2 * vw - baseX;
            if (Math.abs(dx - shiftX) < 0.15) return;
            shiftX = dx;
            HeroStage.info.bg.style.transform = 'translate3d(calc(-50% + ' + dx.toFixed(1) + 'px),-50%,0)';
        }
        return { update: update, layout: layout, parallax: parallax };
    })();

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
    var sized = '';
    function resize() {
        HeroStage.place();
        var w = hero.clientWidth, h = HeroStage.info.h;   // canvas chiếm đúng dải sân khấu (màn rộng: cả khung)
        if (!w || !h) return;
        // Đổi cỡ canvas là xóa hình đang vẽ → chỉ làm khi kích thước thật sự đổi, và vẽ lại ngay để không chớp.
        var key = w + 'x' + h + ' ' + quality + '/' + HeroStage.info.l + '-' + HeroStage.info.r;
        if (key === sized) return;
        sized = key;
        renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, isMobile ? 1 : 1.25) * quality);
        renderer.setSize(w, h, false);
        camera.aspect = w / h;
        camera.updateProjectionMatrix();
        buildPath(w / h);
        arena.layout(w, h);
        renderer.render(scene, camera);
    }
    resize();
    if ('ResizeObserver' in window) { var ro = new ResizeObserver(resize); ro.observe(hero); ro.observe(document.getElementById('hero-stage')); } else window.addEventListener('resize', resize);

    // --- Chuột: camera lắc nhẹ; rồng bay theo con trỏ, đứng yên lâu thì rồng "nghịch" lượn vòng quanh ---
    // Ba chế độ: PATH (không có chuột: bay theo quỹ đạo), FOLLOW (chuột đang di: lượn cạnh con trỏ, lùi ra sau
    // để không che chữ), PLAY (chuột đứng yên > IDLE_PLAY giây: vòng quanh con trỏ, nhào lộn xoay thân).
    var mouse = { x: 0, y: 0 }, mouseIn = false, lastMove = -99;
    var IDLE_PLAY = 2.2;
    var ndc = new THREE.Vector2(), ray = new THREE.Raycaster(), plane = new THREE.Plane(new THREE.Vector3(0, 0, 1), 7);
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
        if (perfWarm > 0) perfWarm--;
        else if (quality > 0.6) {
            perfAcc += dt; perfN++;
            if (perfN >= 90) {
                if (perfAcc / perfN > 1 / 40) { quality = Math.max(0.6, quality - 0.2); resize(); }
                perfAcc = 0; perfN = 0;
            }
        }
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
                goal.set(cursorW.x + side * 2.2, cursorW.y + 1 + Math.sin(time * 2.6) * 0.3, -7.4 + Math.sin(time * 1.3) * 0.4);
                k = 2.4; vmax = 11;
            } else {
                // Nghịch: vòng quanh con trỏ theo hình số 8 có chiều sâu, nhanh dần rồi ổn định
                var a = (time - playStart) * (1.9 + Math.min(time - playStart, 3) * 0.12);
                goal.set(cursorW.x + Math.cos(a) * 2.5, cursorW.y + Math.sin(a * 2) * 1.0 + 0.3, Math.sin(a) * 1.6 - 7.4);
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

        arena.update(dt, time);
        stars.rotation.y = time * 0.012;
        stars.position.x = mouse.x * -0.6;

        camera.position.x += (mouse.x * 0.8 - camera.position.x) * 0.045;
        camera.position.y += (0.4 - mouse.y * 0.4 - camera.position.y) * 0.045;
        camera.lookAt(camTarget);
        arena.parallax();

        renderer.render(scene, camera);
    }

    function start() { if (running) return; running = true; clock.start(); frame(); }
    function stop() { running = false; if (raf) cancelAnimationFrame(raf); raf = 0; }

    if (still) { arena.update(0.001, 1); camera.lookAt(camTarget); renderer.render(scene, camera); hero.classList.add('hero-3d-on'); return; }

    var visible = true;
    if ('IntersectionObserver' in window) {
        new IntersectionObserver(function (es) {
            visible = es[0].isIntersecting;
            if (visible && !document.hidden) start(); else stop();
        }, { threshold: 0.05 }).observe(hero);
    } else start();
    document.addEventListener('visibilitychange', function () { if (document.hidden) stop(); else if (visible) start(); });
    hero.classList.add('hero-3d-on');
});
