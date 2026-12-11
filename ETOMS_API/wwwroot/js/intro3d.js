// Màn mở đầu ETOMS — cảnh 3D (Three.js): logo thẻ vát đùn khối viền vàng kim loại, vệt sáng quét, vòng quỹ đạo,
// tia sáng và hạt sáng trôi về phía camera; lúc đóng màn camera lao xuyên qua logo vào trang chủ.
// Phần lõi (tiến trình, bỏ qua, đóng màn) ở js/intro.js; file này chỉ dựng cảnh rồi gắn vào qua EtomsIntro.attach().
(function () {
    var core = window.EtomsIntro;
    if (!core || !core.running()) return;
    var canvas = document.getElementById('ei-3d');
    if (typeof THREE === 'undefined' || !canvas) { core.fail(); return; }
    try { build3d(canvas, function (api) { core.attach(api); }); } catch (e) { core.fail(); }

    function build3d(cv, onReady) {
        var renderer = new THREE.WebGLRenderer({ canvas: cv, alpha: true, antialias: true, powerPreference: 'high-performance' });
        renderer.outputEncoding = THREE.sRGBEncoding;
        renderer.toneMapping = THREE.ACESFilmicToneMapping;
        renderer.toneMappingExposure = 1.15;
        renderer.setClearColor(0x000000, 0);
        var small = window.innerWidth < 720;

        var scene = new THREE.Scene();
        var camera = new THREE.PerspectiveCamera(35, 1, 0.1, 120);
        camera.position.set(0, 0.2, 17);
        var look = new THREE.Vector3(0, -0.15, 0);

        // Môi trường phản chiếu cho kim loại: dải sáng xanh/vàng vẽ bằng canvas
        var pmrem = new THREE.PMREMGenerator(renderer);
        var envC = document.createElement('canvas'); envC.width = 512; envC.height = 256;
        var eg = envC.getContext('2d');
        var bg = eg.createLinearGradient(0, 0, 0, 256);
        bg.addColorStop(0, '#0b1730'); bg.addColorStop(0.5, '#060b18'); bg.addColorStop(1, '#02040a');
        eg.fillStyle = bg; eg.fillRect(0, 0, 512, 256);
        [[90, 70, '#42d9f5', 70], [300, 60, '#fff3c4', 55], [420, 120, '#3478f6', 80], [200, 150, '#f2c14e', 40]].forEach(function (s) {
            var g = eg.createRadialGradient(s[0], s[1], 0, s[0], s[1], s[3]);
            g.addColorStop(0, s[2]); g.addColorStop(1, 'rgba(0,0,0,0)');
            eg.fillStyle = g; eg.fillRect(0, 0, 512, 256);
        });
        eg.fillStyle = 'rgba(255,255,255,.85)'; eg.fillRect(0, 34, 512, 5);
        var envTex = new THREE.CanvasTexture(envC);
        envTex.mapping = THREE.EquirectangularReflectionMapping;
        envTex.encoding = THREE.sRGBEncoding;
        var env = pmrem.fromEquirectangular(envTex).texture;

        scene.add(new THREE.AmbientLight(0x8fa6d8, 0.35));
        var key = new THREE.DirectionalLight(0xffffff, 1.1); key.position.set(3, 4, 6); scene.add(key);
        var sweepLight = new THREE.PointLight(0x42d9f5, 0, 9); sweepLight.position.set(-5, 1, 2.6); scene.add(sweepLight);
        var rimGold = new THREE.PointLight(0xf2c14e, 1.4, 10); rimGold.position.set(2.5, -2, -2.5); scene.add(rimGold);

        function glowTex(inner) {
            var c = document.createElement('canvas'); c.width = c.height = 128;
            var g = c.getContext('2d');
            var gr = g.createRadialGradient(64, 64, 0, 64, 64, 64);
            gr.addColorStop(0, 'rgba(255,255,255,1)'); gr.addColorStop(inner || 0.3, 'rgba(255,255,255,.45)'); gr.addColorStop(1, 'rgba(255,255,255,0)');
            g.fillStyle = gr; g.fillRect(0, 0, 128, 128);
            return new THREE.CanvasTexture(c);
        }
        var glow = glowTex(0.3);

        // ---- Logo: tấm thẻ vát 4 góc (đúng hình logo ETOMS), đùn khối, viền vàng kim loại ----
        var H = 1.25, C = 0.34;
        var shape = new THREE.Shape();
        shape.moveTo(-H + C, -H); shape.lineTo(H - C, -H); shape.lineTo(H, -H + C); shape.lineTo(H, H - C);
        shape.lineTo(H - C, H); shape.lineTo(-H + C, H); shape.lineTo(-H, H - C); shape.lineTo(-H, -H + C); shape.closePath();
        var DEPTH = 0.36;
        var geo = new THREE.ExtrudeGeometry(shape, { depth: DEPTH, bevelEnabled: true, bevelThickness: 0.07, bevelSize: 0.06, bevelSegments: 4, curveSegments: 4 });
        geo.translate(0, 0, -DEPTH / 2);

        var logoC = document.createElement('canvas'); logoC.width = logoC.height = 1024;
        var lg = logoC.getContext('2d');
        lg.fillStyle = '#0a0f3d'; lg.fillRect(0, 0, 1024, 1024);
        var logoTex = new THREE.CanvasTexture(logoC);
        logoTex.encoding = THREE.sRGBEncoding;
        logoTex.anisotropy = renderer.capabilities.getMaxAnisotropy();
        logoTex.repeat.set(1 / (2 * H), 1 / (2 * H));
        logoTex.offset.set(0.5, 0.5);
        var limg = new Image();
        var api;
        limg.onload = function () { lg.drawImage(limg, 0, 0, 1024, 1024); logoTex.needsUpdate = true; onReady(api); };
        limg.onerror = function () { onReady(api); };
        limg.src = '/images/logo-etoms.svg';

        var faceMat = new THREE.MeshStandardMaterial({ map: logoTex, emissive: 0xffffff, emissiveMap: logoTex, emissiveIntensity: 0.42, metalness: 0.35, roughness: 0.32, envMap: env, envMapIntensity: 0.9 });
        var sideMat = new THREE.MeshStandardMaterial({ color: 0xf2c14e, metalness: 1, roughness: 0.24, envMap: env, envMapIntensity: 1.35 });
        var logo = new THREE.Mesh(geo, [faceMat, sideMat]);
        var logoGroup = new THREE.Group();
        logoGroup.add(logo);
        logoGroup.position.y = 0.55;
        scene.add(logoGroup);

        // Vệt sáng quét chéo trên mặt logo (shader cộng sáng, cắt theo hình thẻ vát)
        var glintMat = new THREE.ShaderMaterial({
            transparent: true, depthWrite: false, blending: THREE.AdditiveBlending,
            uniforms: { uSweep: { value: -2 }, uColor: { value: new THREE.Color(0x9ff0ff) } },
            vertexShader: 'varying vec2 vP; void main(){ vP = position.xy; gl_Position = projectionMatrix*modelViewMatrix*vec4(position,1.0); }',
            fragmentShader: 'uniform float uSweep; uniform vec3 uColor; varying vec2 vP;' +
                'void main(){ float h=' + H.toFixed(2) + '; float c=' + C.toFixed(2) + ';' +
                ' if(abs(vP.x)+abs(vP.y) > 2.0*h-c) discard;' +
                ' float d = (vP.x*0.8 + vP.y*0.6) - uSweep;' +
                ' float a = exp(-d*d*9.0)*0.85 + exp(-d*d*160.0)*0.9;' +
                ' gl_FragColor = vec4(uColor*a, a); }'
        });
        var glint = new THREE.Mesh(new THREE.PlaneGeometry(2 * H, 2 * H), glintMat);
        glint.position.z = DEPTH / 2 + 0.075;
        logoGroup.add(glint);

        // Hai vòng quỹ đạo quanh logo (xanh, vàng)
        function ring(r, color, op) {
            var m = new THREE.Mesh(new THREE.TorusGeometry(r, 0.011, 8, 160),
                new THREE.MeshBasicMaterial({ color: color, transparent: true, opacity: op, blending: THREE.AdditiveBlending, depthWrite: false }));
            scene.add(m); return m;
        }
        var ringA = ring(2.25, 0x42d9f5, 0.75), ringB = ring(2.6, 0xf2c14e, 0.45);
        ringA.position.y = ringB.position.y = 0.55;
        ringA.rotation.set(1.2, 0.3, 0); ringB.rotation.set(1.35, -0.5, 0.4);
        var dotA = new THREE.Sprite(new THREE.SpriteMaterial({ map: glow, color: 0x9ff0ff, blending: THREE.AdditiveBlending, depthWrite: false, transparent: true }));
        dotA.scale.setScalar(0.45); ringA.add(dotA);
        var dotB = new THREE.Sprite(new THREE.SpriteMaterial({ map: glow, color: 0xffe08a, blending: THREE.AdditiveBlending, depthWrite: false, transparent: true }));
        dotB.scale.setScalar(0.38); ringB.add(dotB);

        // Quầng sáng sau logo + các tia sáng toả ra
        var halo = new THREE.Sprite(new THREE.SpriteMaterial({ map: glow, color: 0x2f7dff, transparent: true, opacity: 0.55, blending: THREE.AdditiveBlending, depthWrite: false }));
        halo.scale.setScalar(9); halo.position.set(0, 0.55, -1.6); scene.add(halo);
        var rayC = document.createElement('canvas'); rayC.width = 4; rayC.height = 128;
        var rg = rayC.getContext('2d'); var rgr = rg.createLinearGradient(0, 0, 0, 128);
        rgr.addColorStop(0, 'rgba(255,255,255,0)'); rgr.addColorStop(0.5, 'rgba(255,255,255,1)'); rgr.addColorStop(1, 'rgba(255,255,255,0)');
        rg.fillStyle = rgr; rg.fillRect(0, 0, 4, 128);
        var rayTex = new THREE.CanvasTexture(rayC);
        var rays = new THREE.Group(); rays.position.set(0, 0.55, -3.5); scene.add(rays);
        for (var i = 0; i < 14; i++) {
            var rm = new THREE.Mesh(new THREE.PlaneGeometry(0.05 + Math.random() * 0.12, 16),
                new THREE.MeshBasicMaterial({ map: rayTex, color: i % 3 ? 0x42d9f5 : 0xf2c14e, transparent: true, opacity: 0.05 + Math.random() * 0.09, blending: THREE.AdditiveBlending, depthWrite: false }));
            rm.rotation.z = (i / 14) * Math.PI + Math.random() * 0.2;
            rays.add(rm);
        }

        // Hạt sáng trôi về phía camera (đường hầm), lúc ra trang thì tăng tốc
        var N = small ? 380 : 800;
        var pos = new Float32Array(N * 3), col = new Float32Array(N * 3);
        var palette = [new THREE.Color(0x42d9f5), new THREE.Color(0x3478f6), new THREE.Color(0xf2c14e), new THREE.Color(0xd6e4ff)];
        function seed(j, far) {
            var a = Math.random() * Math.PI * 2, r = 2.4 + Math.random() * 9;
            pos[j * 3] = Math.cos(a) * r; pos[j * 3 + 1] = Math.sin(a) * r * 0.7 + 0.5;
            pos[j * 3 + 2] = far ? -40 - Math.random() * 10 : -40 + Math.random() * 56;
        }
        for (i = 0; i < N; i++) {
            seed(i, false);
            var cc = palette[(Math.random() * palette.length) | 0];
            col[i * 3] = cc.r; col[i * 3 + 1] = cc.g; col[i * 3 + 2] = cc.b;
        }
        var pGeo = new THREE.BufferGeometry();
        pGeo.setAttribute('position', new THREE.BufferAttribute(pos, 3));
        pGeo.setAttribute('color', new THREE.BufferAttribute(col, 3));
        var pMat = new THREE.PointsMaterial({ size: 0.11, map: glow, vertexColors: true, transparent: true, opacity: 0.9, depthWrite: false, blending: THREE.AdditiveBlending });
        scene.add(new THREE.Points(pGeo, pMat));

        // ---- Kích thước ----
        function resize() {
            var w = window.innerWidth, h = window.innerHeight;
            renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, small ? 1.25 : 1.5));
            renderer.setSize(w, h, false);
            camera.aspect = w / h;
            camera.fov = w / h < 0.9 ? 52 : 35;
            camera.updateProjectionMatrix();
        }
        resize();
        window.addEventListener('resize', resize);

        var mouse = { x: 0, y: 0 };
        function onMove(e) { mouse.x = e.clientX / window.innerWidth - 0.5; mouse.y = e.clientY / window.innerHeight - 0.5; }
        window.addEventListener('pointermove', onMove);

        // ---- Chuỗi chuyển động: camera tiến lại, logo xoay vào chính diện, vệt sáng quét ----
        var st = { camZ: 17, spinY: -1.25, logoZ: -5, speed: 6, sweep: -2.2, exitZ: 0 };
        if (window.gsap) {
            gsap.to(st, { camZ: 10.4, duration: 1.9, ease: 'power3.out' });
            gsap.to(st, { spinY: 0, logoZ: 0, duration: 1.7, ease: 'expo.out', delay: 0.1 });
            gsap.timeline({ repeat: -1, repeatDelay: 0.9, delay: 0.85 }).fromTo(st, { sweep: -2.4 }, { sweep: 2.4, duration: 1.05, ease: 'power2.inOut' });
        } else { st.camZ = 10.4; st.spinY = 0; st.logoZ = 0; }

        var clock = new THREE.Clock(), raf3 = 0, alive = true;
        function frame() {
            if (!alive) return;
            raf3 = requestAnimationFrame(frame);
            var dt = Math.min(clock.getDelta(), 0.05), t = clock.elapsedTime;
            camera.position.z = st.camZ + st.exitZ;
            camera.position.x += (mouse.x * 1.2 - camera.position.x) * 0.05;
            camera.position.y += (0.2 - mouse.y * 0.8 - camera.position.y) * 0.05;
            camera.lookAt(look);
            logoGroup.position.z = st.logoZ;
            logoGroup.rotation.y = st.spinY + Math.sin(t * 0.9) * 0.14;
            logoGroup.rotation.x = Math.sin(t * 0.7) * 0.06;
            glintMat.uniforms.uSweep.value = st.sweep;
            sweepLight.position.x = st.sweep * 2.4;
            sweepLight.intensity = Math.max(0, 2.6 - Math.abs(st.sweep) * 1.1);
            ringA.rotation.z += dt * 0.6; ringB.rotation.z -= dt * 0.4;
            dotA.position.set(Math.cos(t * 1.6) * 2.25, Math.sin(t * 1.6) * 2.25, 0);
            dotB.position.set(Math.cos(-t * 1.1) * 2.6, Math.sin(-t * 1.1) * 2.6, 0);
            rays.rotation.z = t * 0.05;
            halo.material.opacity = 0.45 + Math.sin(t * 2) * 0.08;
            for (var j = 0; j < N; j++) {
                pos[j * 3 + 2] += st.speed * dt;
                if (pos[j * 3 + 2] > camera.position.z + 1) seed(j, true);
            }
            pGeo.attributes.position.needsUpdate = true;
            renderer.render(scene, camera);
        }
        frame();
        document.addEventListener('visibilitychange', function () { if (document.hidden) clock.stop(); else clock.start(); });

        api = {
            progress: function (p) { pMat.size = 0.09 + p * 0.05; halo.scale.setScalar(8 + p * 3); },
            exit: function (dur) {
                if (!window.gsap) return;
                gsap.killTweensOf(st);
                gsap.to(st, { exitZ: -(st.camZ - 1.4), duration: dur, ease: 'power3.in' });   // camera lao xuyên qua logo
                gsap.to(st, { speed: 60, duration: dur * 0.7, ease: 'power2.in' });
                gsap.to(st, { sweep: 2.4, duration: dur * 0.5, ease: 'power2.out' });
            },
            dispose: function () {
                alive = false; cancelAnimationFrame(raf3);
                window.removeEventListener('resize', resize);
                window.removeEventListener('pointermove', onMove);
                scene.traverse(function (o) {
                    if (o.geometry) o.geometry.dispose();
                    if (o.material) [].concat(o.material).forEach(function (m) { if (m.map) m.map.dispose(); m.dispose(); });
                });
                env.dispose(); envTex.dispose(); pmrem.dispose();
                renderer.dispose();
                if (renderer.forceContextLoss) renderer.forceContextLoss();
            }
        };
    }
})();
