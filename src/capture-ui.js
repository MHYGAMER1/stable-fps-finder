(() => {
  "use strict";
  if (location.protocol !== "http:" || location.hostname !== "127.0.0.1") return;
  const $ = (id) => document.getElementById(id);
  const messages = {
    armed: ["ارجع للعبة الآن. يبدأ التسجيل بعد ٥ ثوانٍ ويستمر ٣٠ ثانية.", "Switch back to the game now. Capture starts in 5 seconds and lasts 30 seconds."],
    game_not_found: ["ما لقينا عملية اللعبة بهذا الاسم. تأكد إن اللعبة مفتوحة وإن اسم ملفها صحيح.", "No running game matches that executable name."],
    helper_no_connection: ["مكوّن الصلاحية ما اتصل بالأداة بعد تشغيله.", "The elevated capture helper did not connect."],
    helper_invalid_response: ["مكوّن القياس ما أرسل استجابة صالحة.", "The capture helper did not send a valid response."],
    helper_not_elevated: ["مكوّن القياس اشتغل لكن ويندوز ما عطاه صلاحية المسؤول.", "The capture helper did not receive administrator permissions."],
    multiple_processes: ["فيه أكثر من عملية بنفس الاسم. اقفل النسخ الإضافية من اللعبة.", "Multiple processes match this name. Close additional instances of the game."],
    multiple_streams: ["رصدنا أكثر من مسار عرض نشط. التسجيل ما انضاف للمقارنة.", "The capture contains multiple active presentation streams and was discarded."],
    events_lost: ["ويندوز فوّت بعض أحداث الإطار. أعد التسجيل للمقارنة بدقة.", "Windows dropped frame events. Retry the capture."],
    unsupported_windows: ["القياس المباشر يحتاج ويندوز ١١ إصدار 22H2 أو أحدث.", "Direct capture requires Windows 11 version 22H2 or newer."],
    trace_failed: ["تعذّر تشغيل جلسة قياس ويندوز. تقدر تستورد CSV.", "Windows capture could not complete. You can still import CSV."],
    engine_launch: ["مكوّن الصلاحية اشتغل لكن تعذّر تشغيل محرك PresentMon.", "The elevated helper ran but could not launch PresentMon."],
    engine_exit: ["محرك PresentMon توقف أثناء التسجيل. رمز الخروج", "PresentMon stopped during capture. Exit code"],
    helper_launch: ["ويندوز تعذّر عليه فتح طلب الصلاحية. رمز الخطأ", "Windows could not launch the permission request. Error code"],
    elevation_available: ["توقف التسجيل العادي. تقدر تعيد المحاولة بصلاحية المسؤول.", "Normal capture stopped. You can retry with administrator approval."],
    elevated_armed: ["بعد الموافقة في ويندوز، ارجع للعبة خلال ١٠ ثوانٍ. التسجيل يستمر ٣٠ ثانية.", "After approving in Windows, switch back to the game within 10 seconds. Capture lasts 30 seconds."],
    elevation_cancelled: ["تم إلغاء طلب الصلاحية.", "The permission request was cancelled."],
    retry_normal: ["ابدأ تسجيلًا عاديًا من جديد قبل إعادة المحاولة.", "Start a normal capture before retrying with administrator approval."],
    timeout: ["ما اكتمل التسجيل في الوقت المتوقع.", "Recording did not finish in time."],
    done: ["اكتمل التسجيل وأضيف للمقارنة.", "Recording completed and added to the comparison."],
    no_engine: ["محرك القياس غير متاح. تقدر تستورد CSV.", "The capture engine is unavailable. You can still import a CSV."],
    invalid: ["أدخل اسم ملف اللعبة مثل PBZ.exe وحدًا من ١ إلى ١٠٠٠.", "Enter an executable name like PBZ.exe and a cap from 1 to 1000."],
    permissions: ["ويندوز ما سمح ببدء تسجيل الأداء.", "Windows denied access to performance recording."],
    no_frames: ["ما وصلتنا إطارات. تأكد إن اللعبة مفتوحة واسم الملف صحيح.", "No frames received. Check that the game is running and the filename is correct."],
    invalid_csv: ["وصل القياس بصيغة غير مدعومة.", "The capture uses an unsupported format."],
    full: ["امتلأت قائمة التجارب. احذف تجربة قبل التسجيل.", "The run list is full. Remove a run before recording."],
    failure: ["تعذر إكمال القياس. تقدر تستورد CSV.", "Capture did not complete. You can still import a CSV."],
  };
  const section = $("live-capture");
  const start = $("capture-start");
  const retry = $("capture-elevated");
  const gamePicker = $("capture-game");
  const refresh = $("capture-refresh");
  const exeField = $("capture-exe");
  const listMessages = {
    choose: ["اختر لعبتك من القائمة", "Select your game"],
    loading: ["جاري قراءة التطبيقات المفتوحة…", "Finding open apps…"],
    empty: ["ما ظهر تطبيق مفتوح. شغّل اللعبة واضغط تحديث، أو اكتب اسم الملف.", "No apps found. Open the game and refresh, or enter its executable name."],
    error: ["تعذّر جلب القائمة. تقدر تكتب اسم الملف يدويًا.", "Could not load the list. You can enter the executable name manually."],
  };
  let listState = "choose";
  let games = [];

  function renderGames() {
    const locale = document.documentElement.lang === "en" ? 1 : 0;
    const placeholder = new Option(listMessages.choose[locale], "");
    gamePicker.replaceChildren(placeholder, ...games.map(({ exe, label }) => new Option(label, exe)));
    const match = games.find(({ exe }) => exe.toLowerCase() === exeField.value.trim().toLowerCase());
    gamePicker.value = match?.exe ?? "";
    gamePicker.disabled = games.length === 0;
    $("capture-list-status").textContent = listState === "choose" ? "" : listMessages[listState][locale];
  }

  async function refreshGames() {
    listState = "loading";
    refresh.disabled = true;
    renderGames();
    try {
      const response = await fetch("api/games");
      if (!response.ok) throw Error("game_list_failed");
      ({ games } = await response.json());
      listState = games.length ? "choose" : "empty";
    } catch {
      games = [];
      listState = "error";
    } finally {
      refresh.disabled = false;
      renderGames();
    }
  }

  gamePicker.addEventListener("change", () => {
    if (gamePicker.value) exeField.value = gamePicker.value;
    retry.hidden = true;
  });
  exeField.addEventListener("input", () => { renderGames(); retry.hidden = true; });
  refresh.addEventListener("click", refreshGames);
  let status = "";
  let retryFor = null;
  const setStatus = (key = status) => {
    status = key;
    retry.textContent = document.documentElement.lang === "en" ? "Retry with administrator approval" : "إعادة المحاولة بصلاحية المسؤول";
    const [kind, code] = key.split(":");
    const message = messages[kind]?.[document.documentElement.lang === "en" ? 1 : 0] ?? "";
    $("capture-status").textContent = message + (code && /^-?\d+$/.test(code) ? " " + code : "");
  };
  $("language").addEventListener("click", () => { setStatus(); renderGames(); });
  setStatus();
  section.hidden = false;
  refreshGames();
  fetch("api/status").then((r) => r.json()).then(({ engine }) => {
    start.disabled = !engine;
    if (!engine) setStatus("no_engine");
  }).catch(() => setStatus("no_engine"));

  async function startCapture(elevated) {
    if ($("import-button").disabled) return;
    const exe = exeField.value.trim();
    const cap = $("capture-cap").valueAsNumber;
    if (!/^[a-z0-9_][a-z0-9_(). -]{0,119}\.exe$/i.test(exe) ||
        !Number.isInteger(cap) || cap < 1 || cap > 1000) return setStatus("invalid");
    if (elevated && retryFor !== exe) return setStatus("retry_normal");
    const buttons = [start, retry, $("import-button"), $("demo")];
    retry.hidden = true;
    buttons.forEach((button) => { button.disabled = true; });
    setStatus(elevated ? "elevated_armed" : "armed");
    try {
      const response = await fetch(elevated ? "api/capture-elevated" : "api/capture", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ exe }),
      });
      const { csv, error } = await response.json();
      if (!response.ok) throw new Error(error);
      window.acceptStableCapture(exe, csv, cap);
      retryFor = null;
      setStatus("done");
    } catch (error) {
      if (error.message === "elevation_available") retryFor = exe;
      retry.hidden = error.message !== "elevation_available" && error.message !== "elevation_cancelled";
      setStatus(Object.hasOwn(messages, error.message.split(":")[0]) ? error.message : "failure");
    } finally {
      buttons.forEach((button) => { button.disabled = false; });
    }
  }
  start.addEventListener("click", () => startCapture(false));
  retry.addEventListener("click", () => startCapture(true));
})();
