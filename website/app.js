(() => {
  const header = document.querySelector(".site-header");
  const navToggle = document.querySelector(".nav-toggle");
  const nav = document.getElementById("primary-nav");

  const setHeaderState = () => {
    if (header) header.classList.toggle("is-scrolled", window.scrollY > 10);
  };
  setHeaderState();
  window.addEventListener("scroll", setHeaderState, { passive: true });

  if (navToggle && header) {
    const closeNav = () => {
      header.classList.remove("nav-open");
      navToggle.setAttribute("aria-expanded", "false");
      navToggle.setAttribute("aria-label", "打开导航");
    };
    navToggle.addEventListener("click", () => {
      const open = header.classList.toggle("nav-open");
      navToggle.setAttribute("aria-expanded", String(open));
      navToggle.setAttribute("aria-label", open ? "关闭导航" : "打开导航");
    });
    nav?.addEventListener("click", (event) => {
      if (event.target.closest("a")) closeNav();
    });
    document.addEventListener("keydown", (event) => {
      if (event.key === "Escape") closeNav();
    });
    document.addEventListener("click", (event) => {
      if (!header.classList.contains("nav-open")) return;
      if (!event.target.closest(".header-inner")) closeNav();
    });
  }

  // Screenshot preview dialog.
  const dialog = document.getElementById("preview-dialog");
  const previewImage = document.getElementById("preview-image");
  const previewTitle = document.getElementById("preview-title");
  if (dialog && previewImage && previewTitle) {
    document.querySelectorAll("[data-preview]").forEach((trigger) => {
      trigger.addEventListener("click", () => {
        previewImage.src = trigger.dataset.preview;
        previewImage.alt = trigger.dataset.title || "ReleaseDeck 界面预览";
        previewTitle.textContent = trigger.dataset.title || "界面预览";
        if (typeof dialog.showModal === "function") dialog.showModal();
      });
    });
    dialog.querySelector("[data-close-preview]")?.addEventListener("click", () => dialog.close());
    dialog.addEventListener("click", (event) => {
      if (event.target === dialog) dialog.close();
    });
  }

  // Copy SHA-256 with a small fallback for non-secure contexts.
  const copyText = async (text) => {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return;
    }
    const helper = document.createElement("textarea");
    helper.value = text;
    helper.setAttribute("readonly", "");
    helper.style.position = "fixed";
    helper.style.opacity = "0";
    document.body.appendChild(helper);
    helper.select();
    document.execCommand("copy");
    helper.remove();
  };

  document.querySelectorAll(".hash-row").forEach((row) => {
    const code = row.querySelector("[data-checksum]");
    const button = row.querySelector("[data-copy]");
    if (!code || !button) return;
    button.addEventListener("click", async () => {
      const original = button.textContent;
      try {
        await copyText(code.textContent.trim());
        button.textContent = "已复制";
      } catch {
        button.textContent = "请手动复制";
      }
      window.setTimeout(() => { button.textContent = original; }, 1800);
    });
  });

  const year = document.getElementById("year");
  if (year) year.textContent = String(new Date().getFullYear());
})();
