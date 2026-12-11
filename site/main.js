// Language switch (EN/ES), release info from release.json, and the checksum copy button.
// No cookies, no trackers, no requests to other sites.
(function () {
  "use strict";
  var ES = {
    "skip": "Ir al contenido",
    "hero.title": "Sabé cuándo tu PC se calienta, por qué y qué hacer.",
    "hero.lead": "Una app chica para la bandeja de Windows: la temperatura del procesador, la placa de video y los discos, avisos antes de que algo se recaliente o se frene, y el programa que la calentó. Gratis y de código abierto.",
    "hero.download": "Descargar para Windows",
    "hero.version": "Versión",
    "hero.req": "Windows 10 (1809+) u 11, 64 bits",
    "hero.verify": "Verificar la descarga",
    "hero.source": "Código fuente",
    "hero.alt": "El panel: una placa de video frenándose a 90 °C, con el motivo y qué hacer",
    "what.title": "Qué hace",
    "f1.t": "La temperatura en la bandeja",
    "f1.d": "La temperatura de la pieza más caliente, con color según el estado (Bien, Tibio, Caliente, Frenándose, Crítico) y siempre con una palabra.",
    "f2.t": "Avisos que no molestan",
    "f2.d": "Solo cuando el calor dura, una vez por episodio, con pausa entre avisos. Los no críticos esperan mientras jugás en pantalla completa.",
    "f3.t": "Quién la calentó",
    "f3.d": "Los programas que más usaron el procesador o la placa de video mientras estaba caliente, junto con todo lo que abrieron.",
    "f4.t": "Consejos con evidencia",
    "f4.d": "Cada consejo dice qué se midió, cuánto tiempo, contra qué límite y qué hacer. Desde \"no hay nada que arreglar\" hasta \"limpiá los filtros de polvo\".",
    "f5.t": "Qué limita tu juego",
    "f5.d": "La placa de video (lo normal), el procesador o el calor.",
    "f6.t": "Historial",
    "f6.d": "1 hora, 24 horas y 7 días por pieza, con su límite en el gráfico. En español e inglés.",
    "alt.tray": "Ícono de la bandeja mostrando 90 y un cartel con cada pieza",
    "cap.tray": "El ícono de la bandeja y su cartel.",
    "alt.toast": "Notificación: tu placa de video se está frenando por el calor",
    "cap.toast": "Una notificación por episodio de calor, con la evidencia.",
    "how.title": "Cómo funciona y por qué pide permisos de administrador",
    "how.svc.t": "Un servicio de sensores de solo lectura",
    "how.svc.d": "Windows solo deja leer los sensores del procesador, la placa madre y los discos con permisos de administrador. Por eso un pequeño servicio en segundo plano hace solo eso: lee los sensores cada segundo y guarda 30 días de historial. La app que ves corre con tu usuario, sin permisos especiales.",
    "how.ro.t": "Nunca cambia nada",
    "how.ro.d": "Ni ventiladores, ni frecuencias, ni voltajes, ni energía. El servicio no tiene código de red y responde a un único canal privado que solo tu usuario y Windows pueden abrir; nunca ejecuta nada de lo que recibe.",
    "how.drv.t": "El driver PawnIO, para la temperatura del procesador",
    "how.drv.d": "Los sensores de temperatura del procesador solo se pueden leer desde el núcleo de Windows. PawnIO es un driver firmado y de código abierto que usan LibreHardwareMonitor y otras herramientas. No viene incluido: el instalador (desde la 0.2.0) descarga la versión oficial y verifica su huella, o lo instalás desde pawnio.eu. Todo lo demás funciona sin él.",
    "how.priv.t": "Privada desde el diseño",
    "how.priv.d": "Sin cuenta, sin telemetría, sin publicidad. Tus datos quedan en tu PC. La única conexión a internet es \"Buscar actualizaciones\" en Acerca de, y solo cuando hacés clic.",
    "ver.title": "Avisos del antivirus y cómo verificar la descarga",
    "ver.p1": "Las herramientas de sensores usan acceso de bajo nivel, así que algunos antivirus las marcan, y Windows SmartScreen avisa con instaladores nuevos sin firma digital (\"Windows protegió su PC\" → Más información → Ejecutar de todas formas). Cada versión se compila desde el código público con un proceso público de GitHub, y se publica su suma de verificación:",
    "ver.copy": "Copiar",
    "ver.copied": "Copiado.",
    "ver.p2": "Comprobalo en PowerShell:",
    "ver.more": "Más formas de verificar, o compilarlo vos",
    "faq.title": "Preguntas",
    "q1": "¿Es gratis?",
    "a1": "Sí. Gratis, con licencia MIT y de código abierto, sin publicidad, cuenta ni versión paga.",
    "q2": "El procesador no muestra temperatura.",
    "a2": "Instalá el driver gratuito PawnIO y reiniciá. Desde la versión 0.2.0 el instalador lo ofrece (marcado por defecto) y el panel tiene un botón Instalar driver; descarga la versión oficial y verifica su huella. Con la 0.1.0, instalalo desde pawnio.eu.",
    "q8": "¿Por qué necesita un driver?",
    "a8": "Windows solo deja leer los sensores de temperatura del procesador desde el modo kernel. PawnIO es un driver chico, firmado y de código abierto que hace solo eso, en modo lectura; también lo usan LibreHardwareMonitor y otras herramientas. Es opcional: sin él funciona todo menos la temperatura de la CPU.",
    "q7": "¿PawnIO puede molestar al antitrampas de un juego?",
    "a7": "Algunos antitrampas marcan drivers que pueden leer el hardware, PawnIO incluido. Si un juego se queja, desinstalá PawnIO desde Configuración de Windows → Aplicaciones; PC Heat Monitor sigue funcionando sin la temperatura de la CPU, y podés reinstalar el driver después desde el panel.",
    "q3": "¿Hace más lenta o calienta la PC?",
    "a3": "No. Medido en segundo plano: alrededor de 0,01 % de CPU y unos 60 MB de memoria para la app y para el servicio.",
    "q4": "¿Puede controlar los ventiladores u overclockear?",
    "a4": "No, a propósito. Es de solo lectura: te dice qué pasa y qué podés hacer.",
    "q5": "¿Cómo la desinstalo?",
    "a5": "Configuración de Windows → Aplicaciones → PC Heat Monitor → Desinstalar. Quita el servicio, la app y el inicio automático, y pregunta si querés conservar el historial.",
    "q10": "¿El asistente envía mis datos?",
    "a10": "No, de fábrica no. \"Preguntá sobre tu PC\" responde sin conexión, con los números que la app ya midió en tu PC. \"Respuestas más inteligentes\" es opcional y está apagado hasta que conectes uno. Con la IA en tu PC (Ollama), nada sale de la PC. Con Groq, Google o Anthropic, solo cuando tocás Enviar, tu pregunta y un resumen anónimo van a esa empresa: sin nombre de usuario ni de PC, rutas de carpetas, nombre del Wi-Fi, números de serie ni direcciones MAC, y los nombres de los programas solo si lo permitís. Antes del primer envío ves exactamente qué se manda, y el pie de la app avisa que está activado. En el nivel gratis de Google, Google puede usar tus preguntas para mejorar sus productos; la app te lo avisa antes de que lo elijas. El asistente solo responde: no puede cambiar nada.",
    "q11": "¿El asistente es gratis?",
    "a11": "Sí. Las respuestas sin conexión son gratis y lo van a seguir siendo. Para respuestas más inteligentes podés conectar Groq o Google Gemini gratis (sin tarjeta, dentro de sus límites gratis; si llegás a uno, recibís la respuesta sin conexión y podés probar más tarde), o usar una IA gratis en tu propia PC con Ollama (privada, pero lenta sin placa de video). Claude de Anthropic da las mejores respuestas y es pago con tu propia clave: con el modelo Haiku de fábrica, una pregunta cuesta mucho menos de un centavo de dólar.",    "q9": "¿La app usa internet?",
    "q9": "¿La app usa internet?",
    "a9": "Solo cuando vos se lo pedís. \"Buscar actualizaciones\" y la descarga del driver corren cuando hacés clic. La tarjeta Internet lee lo que Windows ya sabe (señal Wi-Fi, tráfico, estado de la conexión) y manda un ping mínimo a tu propio router, que nunca sale de tu red de casa. \"Probar también internet\" hace ping a una dirección (1.1.1.1 de fábrica) cada 15 segundos: está apagado salvo que lo actives en Configuración. Los tests de velocidad abren una página en tu navegador; la app nunca hace uno, y el nombre de tu Wi-Fi nunca se guarda en registros ni en exportaciones.",
    "q6": "¿Funciona en notebooks?",
    "a6": "Sí, en Windows 10 (1809+) y 11, de 64 bits. Los sensores disponibles dependen del equipo; la app avisa cuando alguno no está.",
    "oss.title": "Código abierto",
    "oss.p": "El código, la compilación y cada versión son públicos en GitHub. Se agradecen reportes de errores, de sensores de equipos nuevos y traducciones.",
    "oss.gh": "Ver en GitHub",
    "foot.made": "Hecho por",
    "foot.lic": "Licencia MIT",
    "foot.sec": "Seguridad",
    "foot.priv": "Este sitio no tiene cookies, rastreadores ni analíticas."
  };
  var EN = {};
  var nodes = document.querySelectorAll("[data-i18n]");
  var alts = document.querySelectorAll("[data-i18n-alt]");
  var shots = document.querySelectorAll("img[data-shot]");
  nodes.forEach(function (n) { EN[n.getAttribute("data-i18n")] = n.textContent; });
  alts.forEach(function (n) { EN[n.getAttribute("data-i18n-alt")] = n.getAttribute("alt"); });
  shots.forEach(function (n) { n.setAttribute("data-src-en", n.getAttribute("src")); });

  function apply(lang) {
    var d = lang === "es" ? ES : EN;
    document.documentElement.lang = lang;
    nodes.forEach(function (n) { var k = n.getAttribute("data-i18n"); if (d[k]) n.textContent = d[k]; });
    alts.forEach(function (n) { var k = n.getAttribute("data-i18n-alt"); if (d[k]) n.setAttribute("alt", d[k]); });
    shots.forEach(function (n) { n.setAttribute("src", n.getAttribute("data-src-" + lang) || n.getAttribute("data-src-en")); });
    document.querySelectorAll(".lang button").forEach(function (b) { b.setAttribute("aria-pressed", String(b.getAttribute("data-lang") === lang)); });
  }

  var saved = null;
  try { saved = localStorage.getItem("lang"); } catch (e) { /* storage blocked: fine */ }
  // ?lang=es (links from the Spanish app) wins over the saved choice and the browser language.
  var fromUrl = (/[?&]lang=(en|es)/.exec(location.search) || [])[1];
  var initial = fromUrl || saved || ((navigator.language || "en").toLowerCase().indexOf("es") === 0 ? "es" : "en");
  if (initial === "es") apply("es");
  document.querySelectorAll(".lang button").forEach(function (b) {
    b.addEventListener("click", function () {
      var l = b.getAttribute("data-lang");
      apply(l);
      try { localStorage.setItem("lang", l); } catch (e) { /* ignore */ }
    });
  });

  // A link to one answer (#faq-driver) opens it.
  if (location.hash.length > 1) {
    var target = document.getElementById(location.hash.slice(1));
    if (target && target.tagName === "DETAILS") { target.open = true; target.scrollIntoView(); }
  }

  // Release facts (version, size, SHA-256) live in release.json, updated with each release.
  fetch("release.json", { cache: "no-cache" }).then(function (r) { return r.ok ? r.json() : null; }).then(function (rel) {
    if (!rel) return;
    document.querySelectorAll("[data-release]").forEach(function (n) {
      var v = rel[n.getAttribute("data-release")];
      if (v) n.textContent = v;
    });
  }).catch(function () { /* keep the defaults in the page */ });

  var copy = document.getElementById("copy");
  var copied = document.getElementById("copied");
  copy.addEventListener("click", function () {
    var text = document.getElementById("sha").textContent.trim();
    if (!/^[0-9a-f]{64}$/i.test(text) || !navigator.clipboard) return;
    navigator.clipboard.writeText(text).then(function () {
      copied.hidden = false;
      setTimeout(function () { copied.hidden = true; }, 2500);
    });
  });
})();
