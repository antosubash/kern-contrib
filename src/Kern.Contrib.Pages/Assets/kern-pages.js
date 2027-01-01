(() => {
  const lists = document.querySelectorAll("[data-kern-block-list]");
  for (const list of lists) {
    let dragged = null;
    const targetInput = document.querySelector(list.getAttribute("data-order-input") || "");

    const syncOrder = () => {
      if (!targetInput) return;
      const ids = Array.from(list.querySelectorAll("[data-block-id]"))
        .map((el) => el.getAttribute("data-block-id"))
        .filter(Boolean);
      targetInput.value = ids.join(",");
    };

    list.addEventListener("dragstart", (event) => {
      const item = event.target.closest("[data-block-id]");
      if (!item) return;
      dragged = item;
      item.classList.add("is-dragging");
      event.dataTransfer.effectAllowed = "move";
    });

    list.addEventListener("dragend", () => {
      if (dragged) {
        dragged.classList.remove("is-dragging");
        dragged = null;
        syncOrder();
      }
    });

    list.addEventListener("dragover", (event) => {
      event.preventDefault();
      const target = event.target.closest("[data-block-id]");
      if (!dragged || !target || target === dragged) return;
      const rect = target.getBoundingClientRect();
      const after = event.clientY - rect.top > rect.height / 2;
      list.insertBefore(dragged, after ? target.nextSibling : target);
    });

    syncOrder();
  }
})();
