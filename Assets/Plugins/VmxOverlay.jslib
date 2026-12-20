mergeInto(LibraryManager.library, {
  VmxOverlayHide: function () {
    if (typeof window !== "undefined" && window.__vmxHideOverlay) window.__vmxHideOverlay();
  }
});
