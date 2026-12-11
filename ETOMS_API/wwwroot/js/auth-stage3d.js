// Cảnh 3D trang đăng nhập / đăng ký (Three.js r128 từ CDN, đã có ở trang chủ).
//  - Đăng nhập (data-mode="trophy"): cúp vô địch kim loại thật (PBR + lớp phủ bóng) chiếu sáng bằng "phòng chụp" dựng bằng code,
//    bệ bát giác, vòng năng lượng, cột đèn chiếu, tia sáng, hạt sáng bay lên; camera tiến vào theo dòng thời gian, nghiêng theo chuột.
//    Có file /models/trophy.glb thì nạp model đó thay cho cúp dựng bằng code.
//  - Đăng ký (data-mode="lite"): chỉ vòng năng lượng + hạt sáng + tia sáng (nhẹ, không cúp).
// Không chặn đăng nhập: form dùng được ngay, cảnh dựng lúc trình duyệt rảnh rồi hiện dần.
// Tắt (để ảnh tĩnh) khi: không WebGL, "giảm chuyển động", màn hẹp < 900px. Dừng vẽ khi tab ẩn; giải phóng khi rời trang.
(function () {
    var stage = document.querySelector('.as-visual');
    var canvas = document.getElementById('as-3d');
    if (!stage || !canvas) return;
    var reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    if (reduce || window.innerWidth < 900 || typeof THREE === 'undefined') return;
    var MODE = canvas.getAttribute('data-mode') === 'lite' ? 'lite' : 'trophy';

    function idle(fn, t) { if (window.requestIdleCallback) requestIdleCallback(fn, { timeout: t }); else setTimeout(fn, 120); }
    idle(function () { try { build(); } catch (e) { if (window.console) console.warn('auth-stage3d', e); } }, 700);

    function build() {
        var renderer = new THREE.WebGLRenderer({ canvas: canvas, alpha: true, antialias: (window.devicePixelRatio || 1) < 1.5, powerPreference: 'high-performance' });
        renderer.outputEncoding = THREE.sRGBEncoding;
        renderer.toneMapping = THREE.ACESFilmicToneMapping;
        renderer.toneMappingExposure = 1.05;
        renderer.setClearColor(0x000000, 0);
        var quality = 1;

        var scene = new THREE.Scene();
        scene.fog = new THREE.FogExp2(0x060b18, 0.045);
        var camera = new THREE.PerspectiveCamera(34, 1, 0.1, 120);
        var look = new THREE.Vector3(0, 1.35, 0);

        // ---------- Texture phụ (canvas) ----------
        function radial(stops, size) {
            var c = document.createElement('canvas'); c.width = c.height = size || 128;
            var g = c.getContext('2d'), h = c.width / 2;
            var gr = g.createRadialGradient(h, h, 0, h, h, h);
            stops.forEach(function (s) { gr.addColorStop(s[0], s[1]); });
            g.fillStyle = gr; g.fillRect(0, 0, c.width, c.width);
            return new THREE.CanvasTexture(c);
        }
        var glow = radial([[0, 'rgba(255,255,255,1)'], [0.25, 'rgba(255,255,255,.5)'], [1, 'rgba(255,255,255,0)']]);
        var lin = (function () {
            var c = document.createElement('canvas'); c.width = 4; c.height = 256;
            var g = c.getContext('2d'), gr = g.createLinearGradient(0, 0, 0, 256);
            gr.addColorStop(0, 'rgba(255,255,255,0)'); gr.addColorStop(0.75, 'rgba(255,255,255,.55)'); gr.addColorStop(1, 'rgba(255,255,255,1)');
            g.fillStyle = gr; g.fillRect(0, 0, 4, 256);
            return new THREE.CanvasTexture(c);
        })();
        function add(o) { scene.add(o); return o; }
        function addMat(color, op) { return new THREE.MeshBasicMaterial({ color: color, transparent: true, opacity: op, blending: THREE.AdditiveBlending, depthWrite: false, side: THREE.DoubleSide }); }

        // ---------- "Phòng chụp" ánh sáng cho phản chiếu kim loại (kiểu RoomEnvironment, dựng bằng code) ----------
        var pmrem = new THREE.PMREMGenerator(renderer), envRT = null;
        if (MODE === 'trophy') {
            var room = new THREE.Scene();
            room.background = new THREE.Color(0x05080f);
            var box = new THREE.BoxGeometry(1, 1, 1);
            function panel(color, inten, x, y, z, sx, sy, sz) {
                var m = new THREE.Mesh(box, new THREE.MeshBasicMaterial({ color: new THREE.Color(color).multiplyScalar(inten) }));
                m.position.set(x, y, z); m.scale.set(sx, sy, sz); room.add(m);
            }
            panel(0xffffff, 6, 0, 9, 0, 6, 0.2, 6);          // đèn trần (chính)
            panel(0x42d9f5, 4, -8, 2, 0, 0.2, 7, 4);         // đèn cyan trái
            panel(0x42d9f5, 4, 8, 2, 0, 0.2, 7, 4);          // đèn cyan phải (đối xứng)
            panel(0x3478f6, 3, 0, 3, -9, 10, 4, 0.2);        // tường xanh phía sau
            panel(0xfff1c8, 2.4, 0, 2, 9, 6, 3, 0.2);        // đèn ấm phía trước
            panel(0x0a1430, 1, 0, -6, 0, 30, 0.2, 30);       // sàn tối
            envRT = pmrem.fromScene(room, 0.04);
            scene.environment = envRT.texture;
            box.dispose();
        }

        // ---------- Ánh sáng ----------
        add(new THREE.AmbientLight(0x6a7fb8, 0.25));
        var key = add(new THREE.SpotLight(0xffffff, 0, 30, 0.42, 0.6, 1.4)); key.position.set(0, 11, 2.5); key.target.position.set(0, 1.2, 0); scene.add(key.target);
        var rimL = add(new THREE.PointLight(0x42d9f5, 0, 14)); rimL.position.set(-2.4, 3.2, -3.2);
        var rimR = add(new THREE.PointLight(0x42d9f5, 0, 14)); rimR.position.set(2.4, 3.2, -3.2);
        var warm = add(new THREE.PointLight(0xffd88a, 0, 9)); warm.position.set(0, 2.4, 4.2);

        // ---------- Sàn: đĩa phản quang + vòng đồng tâm đối xứng ----------
        var floor = new THREE.Group(); add(floor);
        var floorDisc = new THREE.Mesh(new THREE.CircleGeometry(9, 96), new THREE.MeshBasicMaterial({
            map: radial([[0, 'rgba(66,140,255,.34)'], [0.35, 'rgba(30,70,160,.14)'], [1, 'rgba(0,0,0,0)']], 256), transparent: true, depthWrite: false }));
        floorDisc.rotation.x = -Math.PI / 2; floor.add(floorDisc);
        var rings = [];
        // 12/12 (tinh chỉnh): sàn chỉ còn 2 vòng chính + 1 vòng đứt quãng, mờ hơn — ánh sáng phục vụ cúp, không lấn cúp
        [[1.75, 0.03, 0x42d9f5, 0.75], [3.2, 0.016, 0x3478f6, 0.3]].forEach(function (d) {
            var m = new THREE.Mesh(new THREE.RingGeometry(d[0], d[0] + d[1], 160), addMat(d[2], d[3]));
            m.rotation.x = -Math.PI / 2; m.position.y = 0.01; floor.add(m); rings.push(m);
        });
        var dash = new THREE.Group();
        for (var s = 0; s < 24; s++) dash.add(new THREE.Mesh(new THREE.RingGeometry(2.45, 2.51, 10, 1, (s / 24) * Math.PI * 2, Math.PI / 34), addMat(0x42d9f5, 0.45)));
        dash.rotation.x = -Math.PI / 2; dash.position.y = 0.012; floor.add(dash); rings.push(dash);

        // ---------- Đèn chiếu thể tích mềm (chỉ trang đăng nhập) ----------
        // Shader: độ sáng giảm theo góc nhìn (mép nón mờ dần, không cạnh cứng) và theo chiều cao (đậm ở đáy, tan ở đỉnh).
        var beamMat = new THREE.ShaderMaterial({
            transparent: true, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide,
            uniforms: { uColor: { value: new THREE.Color(0x7fd8ff) }, uOpacity: { value: 0 } },
            vertexShader: 'varying vec3 vN; varying vec3 vV; varying float vY;' +
                'void main(){ vec4 mv = modelViewMatrix*vec4(position,1.0); vN = normalize(normalMatrix*normal); vV = normalize(-mv.xyz); vY = uv.y; gl_Position = projectionMatrix*mv; }',
            fragmentShader: 'uniform vec3 uColor; uniform float uOpacity; varying vec3 vN; varying vec3 vV; varying float vY;' +
                'void main(){ float f = abs(dot(normalize(vN), normalize(vV))); f = pow(f, 2.2);' +
                ' float h = smoothstep(0.0, 0.35, 1.0 - vY) * smoothstep(1.0, 0.75, 1.0 - vY);' +
                ' float a = f * h * uOpacity; gl_FragColor = vec4(uColor, a); }'
        });
        var beam = new THREE.Mesh(new THREE.CylinderGeometry(0.18, 1.35, 10, 64, 1, true), beamMat);
        beam.position.y = 5.0;
        if (MODE === 'trophy') add(beam);
        // Quầng sáng nền: đăng nhập — sau cúp; đăng ký — ánh sáng tròn sau logo thay cho nón đèn
        var halo = add(new THREE.Sprite(new THREE.SpriteMaterial({ map: glow, color: 0x2a6dff, transparent: true, opacity: 0, blending: THREE.AdditiveBlending, depthWrite: false })));
        if (MODE === 'trophy') { halo.scale.set(7, 7, 1); halo.position.set(0, 2.4, -3.5); }
        else { halo.scale.set(6.5, 6.5, 1); halo.position.set(0, 2.0, -1.5); }
        var rays = new THREE.Group(); rays.position.set(0, 2.2, -5.5);   // giữ chỗ cho vòng vẽ; không còn quạt tia sáng cứng

        // ---------- Hạt sáng: nhỏ, thưa, trôi chậm theo cả chiều sâu ----------
        var N = MODE === 'trophy' ? 200 : 110;
        var pPos = new Float32Array(N * 3), pSpd = new Float32Array(N), pCol = new Float32Array(N * 3);
        var pal = [new THREE.Color(0x42d9f5), new THREE.Color(0x7fb3ff), new THREE.Color(0xdbe9ff), new THREE.Color(0xf2c14e)];
        function seedP(i, any) {
            var a = Math.random() * Math.PI * 2, rr = 1.2 + Math.pow(Math.random(), 0.7) * 6;
            pPos[i * 3] = Math.cos(a) * rr; pPos[i * 3 + 2] = Math.sin(a) * rr * 0.8 - 1;
            pPos[i * 3 + 1] = any ? Math.random() * 8 : -0.2;
            pSpd[i] = 0.08 + Math.random() * 0.22;
        }
        for (var i = 0; i < N; i++) {
            seedP(i, true);
            var cc = pal[i % 9 === 0 ? 3 : (Math.random() * 3) | 0];
            pCol[i * 3] = cc.r; pCol[i * 3 + 1] = cc.g; pCol[i * 3 + 2] = cc.b;
        }
        var pGeo = new THREE.BufferGeometry();
        pGeo.setAttribute('position', new THREE.BufferAttribute(pPos, 3));
        pGeo.setAttribute('color', new THREE.BufferAttribute(pCol, 3));
        var pMat = new THREE.PointsMaterial({ size: 0.055, map: glow, vertexColors: true, transparent: true, opacity: 0, depthWrite: false, blending: THREE.AdditiveBlending });
        add(new THREE.Points(pGeo, pMat));

        // ---------- Vòng năng lượng nghiêng quanh bệ (đối xứng hai bên) ----------
        var orbit = new THREE.Group(); orbit.position.y = MODE === "lite" ? 2.0 : 2.3; if (MODE === "lite") orbit.scale.setScalar(0.52); add(orbit);
        var orbA = new THREE.Mesh(new THREE.TorusGeometry(2.05, 0.008, 8, 200), addMat(0x2fb8ff, 0.6));
        var orbB = new THREE.Mesh(new THREE.TorusGeometry(2.05, 0.008, 8, 200), addMat(0x2fb8ff, 0.6));
        orbA.rotation.set(Math.PI / 2 - 0.2, 0, 0); orbB.rotation.set(Math.PI / 2 + 0.2, 0, 0);
        orbit.add(orbA); orbit.add(orbB);
        var spark = [];
        [orbA, orbB].forEach(function (o) {
            var sp = new THREE.Sprite(new THREE.SpriteMaterial({ map: glow, color: 0xbff6ff, transparent: true, blending: THREE.AdditiveBlending, depthWrite: false }));
            sp.scale.setScalar(0.3); o.add(sp); spark.push(sp);
        });

        // ---------- Cúp vô địch ----------
        var trophy = new THREE.Group(); add(trophy);
        var mats = [];
        if (MODE === 'trophy') buildTrophy();

        function buildTrophy() {
            var chrome = new THREE.MeshPhysicalMaterial({ color: 0xc9d4e4, metalness: 1, roughness: 0.16, clearcoat: 0.8, clearcoatRoughness: 0.12, envMapIntensity: 1.0 });
            var gold = new THREE.MeshPhysicalMaterial({ color: 0xf3c25a, metalness: 1, roughness: 0.2, clearcoat: 0.6, clearcoatRoughness: 0.15, envMapIntensity: 1.2 });
            var dark = new THREE.MeshPhysicalMaterial({ color: 0x141c30, metalness: 0.9, roughness: 0.35, clearcoat: 0.4, envMapIntensity: 0.8 });
            var gem = new THREE.MeshPhysicalMaterial({ color: 0x8ff0ff, emissive: 0x168fbf, emissiveIntensity: 0.9, metalness: 0.1, roughness: 0.05, transmission: 0, clearcoat: 1 });
            var neon = addMat(0x42d9f5, 0.95);
            mats.push(chrome, gold, dark, gem, neon);

            // Bệ bát giác 3 tầng, mép đèn neon
            var y = 0;
            [[1.45, 0.22], [1.18, 0.2], [0.92, 0.18]].forEach(function (t) {
                var c = new THREE.Mesh(new THREE.CylinderGeometry(t[0], t[0] + 0.05, t[1], 8), dark);
                c.position.y = y + t[1] / 2; c.rotation.y = Math.PI / 8; trophy.add(c);
                var e = new THREE.Mesh(new THREE.TorusGeometry(t[0] * 1.005, 0.014, 6, 8), neon);
                e.rotation.set(Math.PI / 2, 0, Math.PI / 8); e.position.y = y + t[1]; trophy.add(e);
                y += t[1];
            });
            // Thân cúp: tiện tròn (lathe) — chân, cổ thắt, bầu cúp loe, vành
            var P = [[0, 0], [0.62, 0], [0.64, 0.05], [0.5, 0.11], [0.3, 0.2], [0.2, 0.42], [0.15, 0.8], [0.13, 1.1], [0.2, 1.22], [0.14, 1.3],
                [0.2, 1.42], [0.46, 1.62], [0.66, 1.9], [0.78, 2.25], [0.82, 2.55], [0.84, 2.7], [0.77, 2.72], [0.74, 2.56], [0.69, 2.26], [0.55, 1.95], [0, 1.85]]
                .map(function (p) { return new THREE.Vector2(p[0], p[1]); });
            var body = new THREE.Mesh(new THREE.LatheGeometry(P, 96), chrome);
            body.position.y = y; trophy.add(body);
            // Vành vàng ở chân và miệng cúp
            [[0.63, 0.04, 0.02], [0.83, 2.71, 0.026], [0.2, 1.3, 0.03]].forEach(function (b) {
                var t = new THREE.Mesh(new THREE.TorusGeometry(b[0], b[2], 12, 96), gold);
                t.rotation.x = Math.PI / 2; t.position.y = y + b[1]; trophy.add(t);
            });
            // Hai quai cúp đối xứng (ống uốn theo đường cong)
            [-1, 1].forEach(function (sd) {
                var curve = new THREE.CatmullRomCurve3([
                    new THREE.Vector3(sd * 0.7, y + 2.45, 0), new THREE.Vector3(sd * 1.22, y + 2.5, 0), new THREE.Vector3(sd * 1.34, y + 2.08, 0),
                    new THREE.Vector3(sd * 1.05, y + 1.72, 0), new THREE.Vector3(sd * 0.55, y + 1.6, 0)]);
                var h = new THREE.Mesh(new THREE.TubeGeometry(curve, 64, 0.055, 14, false), chrome);
                trophy.add(h);
                var tip = new THREE.Mesh(new THREE.SphereGeometry(0.075, 20, 14), gold);
                tip.position.set(sd * 1.34, y + 2.08, 0); trophy.add(tip);
            });
            // Huy hiệu giữa bầu cúp (mặt trước) + viên pha lê lơ lửng phía trên
            var badge = new THREE.Mesh(new THREE.CylinderGeometry(0.26, 0.26, 0.05, 6), gold);
            badge.rotation.x = Math.PI / 2; badge.position.set(0, y + 2.12, 0.7); trophy.add(badge);
            var core = new THREE.Mesh(new THREE.OctahedronGeometry(0.14, 0), gem);
            core.position.set(0, y + 2.12, 0.75); trophy.add(core);
            var crystal = new THREE.Mesh(new THREE.OctahedronGeometry(0.26, 0), gem);
            crystal.scale.y = 1.5; crystal.position.y = y + 3.25; trophy.add(crystal);
            trophy.userData.crystal = crystal;
            var cg = new THREE.Sprite(new THREE.SpriteMaterial({ map: glow, color: 0x42d9f5, transparent: true, opacity: 0.85, blending: THREE.AdditiveBlending, depthWrite: false }));
            cg.scale.setScalar(1.7); cg.position.copy(crystal.position); trophy.add(cg);
            trophy.userData.cglow = cg;
            trophy.userData.topY = y + 3.25;

            // Có model cúp tải về (/models/trophy.glb) thì dùng model đó thay cho phần thân dựng bằng code
            var url = canvas.getAttribute('data-model');
            if (url) fetch(url, { method: 'HEAD' }).then(function (res) {
                if (!res.ok) return;
                var s = document.createElement('script');
                s.src = 'https://cdn.jsdelivr.net/npm/three@0.128.0/examples/js/loaders/GLTFLoader.js';
                s.onload = function () {
                    new THREE.GLTFLoader().load(url, function (g) {
                        var m = g.scene, bb = new THREE.Box3().setFromObject(m), sz = bb.getSize(new THREE.Vector3());
                        m.scale.setScalar(3.0 / Math.max(sz.y, 0.001));
                        bb.setFromObject(m); m.position.y = y - bb.min.y; m.position.x -= (bb.min.x + bb.max.x) / 2; m.position.z -= (bb.min.z + bb.max.z) / 2;
                        [body].concat(trophy.children.filter(function (o) { return o.position.y > y - 0.001 && o !== crystal && o !== cg; })).forEach(function (o) { o.visible = false; });
                        trophy.add(m);
                    });
                };
                document.head.appendChild(s);
            }).catch(function () { });
        }

        // ---------- Kích thước ----------
        function resize() {
            var w = stage.clientWidth, h = stage.clientHeight;
            if (!w || !h) return;
            renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 1.5) * quality);
            renderer.setSize(w, h, false);
            camera.aspect = w / h;
            camera.fov = w / h < 0.85 ? 44 : 34;
            camera.updateProjectionMatrix();
        }
        resize();
        var ro = window.ResizeObserver ? new ResizeObserver(resize) : null;
        if (ro) ro.observe(stage); else window.addEventListener('resize', resize);

        var mouse = { x: 0, y: 0 };
        function onMove(e) { var r = stage.getBoundingClientRect(); mouse.x = (e.clientX - r.left) / r.width - 0.5; mouse.y = (e.clientY - r.top) / r.height - 0.5; }
        window.addEventListener('pointermove', onMove, { passive: true });

        // ---------- Dòng thời gian mở màn ----------
        // nền → hạt → đèn bật → cúp trồi lên + xoay vào chính diện → vòng năng lượng → tia sáng (form do CSS/GSAP phía trang lo)
        var st = { camZ: 17, camY: 0.4, light: 0, rise: -2.4, spin: -Math.PI * 0.9, particles: 0, orbit: 0, rays: 0 };
        var done = function () { stage.classList.add('as-on'); };
        if (window.gsap) {
            var tl = gsap.timeline({ onStart: done });
            tl.to(st, { particles: 1, duration: 1.2, ease: 'power1.out' }, 0)
              .to(st, { light: 1, duration: 1.4, ease: 'power2.inOut' }, 0.25)
              .to(st, { rise: 0, duration: 1.6, ease: 'expo.out' }, 0.45)
              .to(st, { spin: 0, duration: 2.2, ease: 'expo.out' }, 0.45)
              .to(st, { camZ: MODE === 'trophy' ? 14.2 : 13, camY: 3.1, duration: 2.4, ease: 'power3.out' }, 0)
              .to(st, { orbit: 1, duration: 1.0, ease: 'power2.out' }, 1.1)
              .to(st, { rays: 1, duration: 1.4, ease: 'power2.out' }, 1.2);
        } else { st.camZ = 14.2; st.camY = 3.1; st.light = st.particles = st.orbit = st.rays = 1; st.rise = st.spin = 0; done(); }

        // ---------- Vòng vẽ ----------
        var clock = new THREE.Clock(), raf = 0, alive = true, perfAcc = 0, perfN = 0, warm2 = 60;
        function frame() {
            if (!alive) return;
            raf = requestAnimationFrame(frame);
            var dt = Math.min(clock.getDelta(), 0.05), t = clock.elapsedTime;
            if (warm2 > 0) warm2--;
            else if (quality > 0.6) { perfAcc += dt; if (++perfN >= 90) { if (perfAcc / perfN > 1 / 40) { quality -= 0.2; resize(); } perfAcc = 0; perfN = 0; } }

            camera.position.x += (mouse.x * 1.6 - camera.position.x) * 0.04;
            camera.position.y += (st.camY - mouse.y * 0.9 - camera.position.y) * 0.04;
            camera.position.z = st.camZ;
            camera.lookAt(look);

            key.intensity = (1.9 + Math.sin(t * 0.5) * 0.12) * st.light; rimL.intensity = rimR.intensity = 1.6 * st.light; warm.intensity = 0.55 * st.light;
            beamMat.uniforms.uOpacity.value = (0.22 + Math.sin(t * 0.5) * 0.03) * st.light;
            halo.material.opacity = (MODE === 'trophy' ? 0.3 : 0.38) * st.light;
            rings.forEach(function (rg, i) { rg.rotation.z += dt * [0.03, -0.018, 0.06][i % 3]; });
            orbA.material.opacity = orbB.material.opacity = 0.38 * st.orbit;
            orbit.rotation.y += dt * 0.5;
            spark[0].position.set(Math.cos(t * 1.4) * 2.05, Math.sin(t * 1.4) * 2.05, 0);
            spark[1].position.set(Math.cos(-t * 1.4 + Math.PI) * 2.05, Math.sin(-t * 1.4 + Math.PI) * 2.05, 0);
            spark[0].material.opacity = spark[1].material.opacity = st.orbit;

            if (MODE === 'trophy') {
                trophy.position.y = st.rise;
                trophy.rotation.y = st.spin + t * 0.22;   // xoay đều, chậm — không lắc
                var cr = trophy.userData.crystal;
                if (cr) { cr.rotation.y += dt * 1.2; cr.position.y = trophy.userData.topY + Math.sin(t * 1.8) * 0.08; trophy.userData.cglow.position.y = cr.position.y; trophy.userData.cglow.material.opacity = 0.7 + Math.sin(t * 2.4) * 0.2; }
            }

            pMat.opacity = 0.9 * st.particles;
            for (var j = 0; j < N; j++) {
                pPos[j * 3 + 1] += pSpd[j] * dt;
                pPos[j * 3 + 2] += dt * 0.06; pPos[j * 3] += Math.sin(t * 0.3 + j) * 0.0008;
                if (pPos[j * 3 + 1] > 9) seedP(j, false);
            }
            pGeo.attributes.position.needsUpdate = true;
            renderer.render(scene, camera);
        }
        frame();
        document.addEventListener('visibilitychange', function () {
            if (document.hidden) { cancelAnimationFrame(raf); clock.stop(); }
            else if (alive) { clock.start(); frame(); }
        });
        window.addEventListener('pagehide', function () {
            alive = false; cancelAnimationFrame(raf);
            window.removeEventListener('pointermove', onMove);
            if (ro) ro.disconnect();
            scene.traverse(function (o) {
                if (o.geometry) o.geometry.dispose();
                if (o.material) [].concat(o.material).forEach(function (m) { if (m.map) m.map.dispose(); if (m.alphaMap) m.alphaMap.dispose(); m.dispose(); });
            });
            if (envRT) envRT.dispose(); pmrem.dispose();
            renderer.dispose();
        });
    }
})();
