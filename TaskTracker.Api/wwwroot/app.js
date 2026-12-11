const state = { users: [], projects: [], tasks: [], projectMembersById: {}, currentTask: null, currentUser: null };
const $ = (selector) => document.querySelector(selector);
const escapeHtml = (value) => String(value ?? "").replace(/[&<>"']/g, (character) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[character]);

async function api(path, options = {}) {
  const headers = new Headers(options.headers || {});
  const token = sessionStorage.getItem("tasktracker.accessToken");
  if (token) headers.set("Authorization", `Bearer ${token}`);
  const response = await fetch(path, { ...options, headers });
  if (response.status === 401 && token) showAuth("Сесію завершено. Увійдіть знову.");
  if (!response.ok) {
    let message = `HTTP ${response.status}`;
    try {
      const problem = await response.json();
      message = problem.detail || problem.title || problem.message || message;
      if (problem.errors) message = Object.values(problem.errors).flat().join(" ");
    } catch { /* The response may not contain JSON. */ }
    throw new Error(message);
  }
  if (response.status === 204) return null;
  return response.json();
}

function showAuth(message = "") {
  sessionStorage.removeItem("tasktracker.accessToken");
  sessionStorage.removeItem("tasktracker.user");
  state.currentUser = null;
  $("#app-shell").hidden = true;
  $("#auth-screen").hidden = false;
  $("#login-form").hidden = false;
  $("#member-registration-form").hidden = true;
  $("#auth-error").textContent = message;
  $("#auth-error").hidden = !message;
  $("#member-registration-error").hidden = true;
}

function showNotice(message, kind = "success") {
  const notice = $("#notice");
  notice.textContent = message;
  notice.className = `notice ${kind}`;
  notice.hidden = false;
  window.clearTimeout(showNotice.timer);
  showNotice.timer = window.setTimeout(() => { notice.hidden = true; }, 5500);
}

function formValues(form) { return Object.fromEntries(new FormData(form).entries()); }
function optionList(users, selected = "") {
  return users.map((user) => `<option value="${user.id}" ${user.id === selected ? "selected" : ""}>${escapeHtml(user.displayName)} · ${escapeHtml(roleLabel(user.role))}</option>`).join("");
}

async function loadData() {
  const health = await api("/api/health");
  state.users = await api("/api/users");
  const authenticatedUser = state.users.find((user) => user.id === state.currentUser?.id);
  if (!authenticatedUser) {
    showAuth("Ваш обліковий запис більше не доступний. Увійдіть знову.");
    return;
  }
  state.currentUser = authenticatedUser;
  sessionStorage.setItem("tasktracker.user", JSON.stringify(authenticatedUser));
  state.projects = await api("/api/projects");
  state.tasks = await api("/api/tasks");
  state.projectMembersById = Object.fromEntries(await Promise.all(state.projects.map(async (project) => [project.id, await api(`/api/projects/${project.id}/members`)])));
  $("#connection").textContent = `API ${health.status === "Running" ? "працює" : "недоступний"}`;
  $("#connection").className = "connection online";
  render();
}

function roleLabel(role) {
  return ({ Admin: "Адміністратор", ProjectManager: "Керівник проєкту", Member: "Учасник" })[role] || role;
}

function render() {
  const role = state.currentUser?.role;
  const isAdmin = role === "Admin";
  $("#admin-nav").hidden = !isAdmin;
  $("#show-project-form").hidden = !["Admin", "ProjectManager"].includes(role);
  $("#signed-in-user").textContent = state.currentUser ? `${state.currentUser.displayName} · ${roleLabel(role)}` : "";
  const activeProject = $("#project-filter").value;
  const activeTasks = state.tasks.filter((task) => task.status !== "Done").length;
  $("#summary").innerHTML = [
    ["Учасники команди", state.users.length, "♧", "#eaf4ef"],
    ["Активні проєкти", state.projects.length, "▦", "#eef0fc"],
    ["Активні задачі", activeTasks, "☷", "#fff3e5"],
    ["Виконано", state.tasks.filter((task) => task.status === "Done").length, "✓", "#edf5e6"]
  ].map(([label, count, icon, tone]) => `<article class="metric"><span class="metric-icon" style="--metric-tone:${tone}">${icon}</span><div><span>${label}</span><strong>${count}</strong></div></article>`).join("");
  $("#project-count").textContent = state.projects.length;
  $("#task-count").textContent = state.tasks.filter((task) => task.status !== "Done").length;
  $("#user-count").textContent = state.users.length;

  $("#users").innerHTML = state.users.length ? state.users.map((user) => `<article class="user-card"><span class="user-avatar">${escapeHtml(user.displayName.trim().split(/\s+/).slice(0, 2).map((part) => part[0]).join("").toUpperCase())}</span><div class="user-details"><strong>${escapeHtml(user.displayName)}</strong><span>${escapeHtml(user.email)}</span><small>${escapeHtml(roleLabel(user.role))}</small></div></article>`).join("") : '<div class="empty-state">Команда поки порожня.</div>';
  $("#team-caption").textContent = `${state.users.length} учасників`;
  if (isAdmin) renderAdminUsers();
  else {
    $("#admin-user-count").textContent = "";
    $("#admin-users").replaceChildren();
  }
  const managerUsers = state.users.filter((user) => ["Admin", "ProjectManager"].includes(user.role));
  $("#project-owner").innerHTML = '<option value="">Оберіть власника…</option>' + optionList(managerUsers);
  $("#comment-author").innerHTML = '<option value="">Хто коментує?</option>' + optionList(state.users);
  $("#file-uploader").innerHTML = '<option value="">Хто додає файл?</option>' + optionList(state.users);

  $("#project-filter").innerHTML = state.projects.length ? `<option value="">Усі проєкти</option>${state.projects.map((project) => `<option value="${project.id}">${escapeHtml(project.name)}</option>`).join("")}` : '<option value="">Немає проєктів</option>';
  if (state.projects.some((project) => project.id === activeProject)) $("#project-filter").value = activeProject;
  $("#projects-caption").textContent = `${state.projects.length} проєктів`;
  $("#projects").innerHTML = state.projects.length ? state.projects.map((project) => {
    const members = state.projectMembersById[project.id] || [];
    const currentIds = new Set([project.ownerUserId, ...members.map((member) => member.userId)]);
    const availableUsers = state.users.filter((user) => !currentIds.has(user.id));
    return `<article class="project-card"><div class="project-card-top"><span class="project-symbol">${escapeHtml(project.name.trim().charAt(0).toUpperCase())}</span><button class="icon-button project-delete" data-delete-project="${project.id}" type="button" aria-label="Видалити проєкт">···</button></div><button class="project-name" type="button" data-select-project="${project.id}">${escapeHtml(project.name)}</button><p class="project-description">${escapeHtml(project.description || "Робочий простір для вашої команди.")}</p><div class="project-progress"><span>${project.taskCount} задач</span><span>${project.memberCount} учасників</span></div><div class="project-card-members"><span class="owner-label">Власник: ${escapeHtml(project.ownerName)}</span><div class="member-list">${members.map((member) => `<span class="member-chip">${escapeHtml(member.displayName)} <button type="button" data-remove-member="${member.userId}" data-project-id="${project.id}" aria-label="Видалити учасника">×</button></span>`).join("")}</div></div><div class="project-actions"><select data-member-select="${project.id}" aria-label="Новий учасник"><option value="">Додати до команди…</option>${optionList(availableUsers)}</select><button data-add-member="${project.id}" type="button" ${availableUsers.length ? "" : "disabled"}>Додати</button></div></article>`;
  }).join("") : '<div class="empty-state">Тут з’являться ваші проєкти. Створіть перший робочий простір.</div>';
  $("#overview-projects").innerHTML = state.projects.length ? state.projects.slice(0, 3).map((project) => `<button class="overview-project" type="button" data-select-project="${project.id}"><span class="project-symbol">${escapeHtml(project.name.trim().charAt(0).toUpperCase())}</span><span><strong>${escapeHtml(project.name)}</strong><small>${project.taskCount} задач · ${project.memberCount} учасників</small></span><span class="overview-arrow">→</span></button>`).join("") : '<div class="empty-state">Створіть перший проєкт, щоб організувати командну роботу.</div>';
  $("#overview-team").innerHTML = state.users.length ? state.users.slice(0, 5).map((user) => `<div class="team-row"><span class="user-avatar small-avatar">${escapeHtml(user.displayName.trim().split(/\s+/).slice(0, 2).map((part) => part[0]).join("").toUpperCase())}</span><span><strong>${escapeHtml(user.displayName)}</strong><small>${escapeHtml(roleLabel(user.role))}</small></span></div>`).join("") : '<p class="empty">Учасників ще не додано.</p>';
  renderBoard();
}

function renderAdminUsers() {
  const adminCount = state.users.filter((user) => user.role === "Admin").length;
  $("#admin-user-count").textContent = `${state.users.length} користувачів`;
  $("#admin-users").innerHTML = state.users.length ? state.users.map((user) => {
    const isCurrentUser = user.id === state.currentUser?.id;
    const protectsLastAdmin = user.role === "Admin" && adminCount === 1;
    const roleDisabled = isCurrentUser || protectsLastAdmin;
    return `<article class="admin-user-row"><div class="admin-user-identity"><span class="user-avatar">${escapeHtml(user.displayName.trim().split(/\s+/).slice(0, 2).map((part) => part[0]).join("").toUpperCase())}</span><span><strong>${escapeHtml(user.displayName)}</strong><small>${escapeHtml(user.email)}</small></span></div><div class="admin-user-actions"><label>Роль<select data-user-role="${user.id}" ${roleDisabled ? "disabled" : ""}><option value="Member" ${user.role === "Member" ? "selected" : ""}>Учасник</option><option value="ProjectManager" ${user.role === "ProjectManager" ? "selected" : ""}>Керівник проєкту</option><option value="Admin" ${user.role === "Admin" ? "selected" : ""}>Адміністратор</option></select></label><button class="button secondary" type="button" data-save-user="${user.id}" ${roleDisabled ? "disabled" : ""}>Зберегти роль</button><button class="button danger" type="button" data-delete-user="${user.id}" ${isCurrentUser || protectsLastAdmin ? "disabled" : ""}>Видалити</button></div></article>`;
  }).join("") : '<div class="empty-state">Користувачів поки немає.</div>';
}

function updateTaskAssignees() {
  const projectId = $("#project-filter").value;
  const project = state.projects.find((item) => item.id === projectId);
  const memberIds = project ? new Set([project.ownerUserId, ...(state.projectMembersById[project.id] || []).map((member) => member.userId)]) : null;
  const availableUsers = memberIds ? state.users.filter((user) => memberIds.has(user.id)) : state.users;
  const selected = $("#task-assignee").value;
  $("#task-assignee").innerHTML = '<option value="">Без виконавця</option>' + optionList(availableUsers, selected);
}

function renderBoard() {
  const projectId = $("#project-filter").value;
  const project = state.projects.find((item) => item.id === projectId);
  $("#board-title").textContent = project ? project.name : "Усі задачі";
  const search = $("#task-search").value.trim().toLocaleLowerCase("uk");
  const tasks = state.tasks.filter((task) => (!projectId || task.projectId === projectId) && (!search || `${task.title} ${task.assigneeName || ""}`.toLocaleLowerCase("uk").includes(search)));
  const statuses = [["Todo", "До виконання", "Почніть із наступного кроку"], ["InProgress", "У роботі", "Те, над чим працює команда"], ["Done", "Готово", "Виконана робота"]];
  $("#board").innerHTML = statuses.map(([status, title, description]) => {
    const group = tasks.filter((task) => task.status === status);
    return `<section class="column column-${status.toLowerCase()}"><div class="column-head"><span class="column-indicator"></span><strong>${title}</strong><span class="column-count">${group.length}</span></div><p class="column-description">${description}</p><div class="column-cards">${group.length ? group.map((task) => {
      const dueDate = task.dueAtUtc ? new Date(task.dueAtUtc).toLocaleDateString("uk-UA", { day: "numeric", month: "short" }) : "";
      const priority = ({ Low: "Низький", Medium: "Звичайний", High: "Високий", Urgent: "Терміновий" })[task.priority] || task.priority;
      const taskProject = state.projects.find((item) => item.id === task.projectId);
      return `<article class="task-card" data-task="${task.id}"><div class="task-card-labels"><span class="priority priority-${task.priority.toLowerCase()}">${escapeHtml(priority)}</span>${dueDate ? `<span class="due-date">◷ ${escapeHtml(dueDate)}</span>` : ""}</div><strong>${escapeHtml(task.title)}</strong>${!projectId && taskProject ? `<small class="task-project-name">${escapeHtml(taskProject.name)}</small>` : ""}<div class="task-card-footer"><span class="task-assignee">${task.assigneeName ? `<span class="avatar-mini">${escapeHtml(task.assigneeName.trim().charAt(0).toUpperCase())}</span>${escapeHtml(task.assigneeName)}` : "Не призначено"}</span><span class="task-open">→</span></div></article>`;
    }).join("") : `<div class="column-empty">${search ? "Нічого не знайдено" : "Немає задач"}</div>`}</div></section>`;
  }).join("");
  updateTaskAssignees();
}

async function loadStage4() {
  try {
    const [dashboard, notifications] = await Promise.all([
      api("/api/dashboard"),
      api("/api/notifications")
    ]);
    $("#stage4-dashboard").innerHTML = `<div class="team-row"><span><strong>${dashboard.userCount}</strong><small>Користувачів</small></span></div><div class="team-row"><span><strong>${dashboard.projectCount}</strong><small>Проєктів</small></span></div><div class="team-row"><span><strong>${dashboard.taskCount}</strong><small>Задач</small></span></div><div class="team-row"><span><strong>${dashboard.activeTaskCount}</strong><small>Активних задач</small></span></div><div class="team-row"><span><strong>${dashboard.doneTaskCount}</strong><small>Виконано</small></span></div>`;
    $("#stage4-notifications").innerHTML = notifications.length ? notifications.map((item) => `<div class="team-row"><span><strong>${escapeHtml(item.message)}</strong><small>${new Date(item.createdAtUtc).toLocaleString("uk-UA")}</small></span></div>`).join("") : '<p class="empty">Прострочених задач поки немає.</p>';
  } catch (error) { showNotice(error.message, "error"); }
}

const pageTitles = {
  overview: ["РОБОЧИЙ ПРОСТІР", "Огляд"],
  projects: ["ПЛАНУВАННЯ", "Проєкти"],
  tasks: ["ВИКОНАННЯ", "Задачі"],
  team: ["УЧАСНИКИ", "Команда"],
  admin: ["АДМІНІСТРУВАННЯ", "Адмін-панель"],
  integrations: ["СИСТЕМНІ ІНТЕГРАЦІЇ", "Інтеграції"]
};

function navigateTo(page) {
  if (!pageTitles[page]) return;
  if (page === "admin" && state.currentUser?.role !== "Admin") {
    navigateTo("overview");
    return;
  }
  document.querySelectorAll(".page-view").forEach((view) => {
    const active = view.id === `page-${page}`;
    view.hidden = !active;
    view.classList.toggle("active", active);
  });
  document.querySelectorAll(".nav-link").forEach((link) => {
    const active = link.dataset.page === page;
    link.classList.toggle("active", active);
    if (active) link.setAttribute("aria-current", "page");
    else link.removeAttribute("aria-current");
  });
  $("#page-eyebrow").textContent = pageTitles[page][0];
  $("#page-title").textContent = pageTitles[page][1];
  if (page === "integrations") loadStage4();
}

function showTaskForm() {
  if (!state.projects.length) {
    navigateTo("projects");
    $("#project-create-panel").hidden = false;
    $("#project-form [name=name]").focus();
    showNotice("Спершу створіть проєкт, щоб додати задачу.", "error");
    return;
  }
  navigateTo("tasks");
  if (!$("#project-filter").value) {
    $("#project-filter").value = state.projects[0].id;
    renderBoard();
  }
  $("#task-form").hidden = false;
  $("#task-form [name=title]").focus();
}

function fillParticipantOptions(project, selectedUserId = "") {
  const users = state.users.filter((user) => user.id === project.ownerUserId || state.projectMembers.some((member) => member.userId === user.id));
  $("#task-edit-assignee").innerHTML = '<option value="">Без виконавця</option>' + optionList(users, selectedUserId);
  $("#comment-author").innerHTML = '<option value="">Хто коментує?</option>' + optionList(users, selectedUserId);
  $("#file-uploader").innerHTML = '<option value="">Хто додає файл?</option>' + optionList(users);
}

async function openTask(taskId) {
  const task = state.tasks.find((item) => item.id === taskId);
  if (!task) return;
  state.currentTask = task;
  $("#dialog-title").textContent = task.title;
  $("#task-detail-form [name=taskId]").value = task.id;
  $("#task-detail-form [name=title]").value = task.title;
  $("#task-detail-form [name=description]").value = task.description || "";
  $("#task-detail-form [name=status]").value = task.status;
  $("#task-detail-form [name=priority]").value = task.priority;
  $("#start-task").hidden = task.status !== "Todo";
  $("#complete-task").hidden = task.status === "Done";
  const project = state.projects.find((item) => item.id === task.projectId);
  $("#delete-task").hidden = state.currentUser?.role !== "Admin";
  state.projectMembers = project ? await api(`/api/projects/${project.id}/members`) : [];
  $("#task-detail-form [name=dueAtUtc]").value = task.dueAtUtc ? new Date(task.dueAtUtc).toISOString().slice(0, 10) : "";
  fillParticipantOptions(project, task.assigneeUserId || "");
  const [comments, attachments] = await Promise.all([
    api(`/api/comments?taskItemId=${task.id}`), api(`/api/attachments?taskItemId=${task.id}`)
  ]);
  $("#comments").innerHTML = comments.length ? comments.map((comment) => `<div class="list-row"><div>${escapeHtml(comment.body)}<small>${escapeHtml(comment.authorName)}</small></div></div>`).join("") : '<p class="empty">Коментарів ще немає.</p>';
  $("#attachments").innerHTML = attachments.length ? attachments.map((attachment) => `<div class="list-row"><div><a href="#" data-download-attachment="${attachment.id}" data-file-name="${escapeHtml(attachment.fileName)}">${escapeHtml(attachment.fileName)}</a><small>${attachment.sizeBytes} байт · ${escapeHtml(attachment.uploadedByName)}</small></div><button type="button" data-delete-attachment="${attachment.id}">Видалити</button></div>`).join("") : '<p class="empty">Файлів ще немає.</p>';
  if (!$("#task-dialog").open) $("#task-dialog").showModal();
}

function activateSession(authentication) {
  sessionStorage.setItem("tasktracker.accessToken", authentication.accessToken);
  sessionStorage.setItem("tasktracker.user", JSON.stringify(authentication.user));
  state.currentUser = authentication.user;
  $("#auth-screen").hidden = true;
  $("#app-shell").hidden = false;
}

$("#login-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  try {
    const authentication = await api("/api/auth/login", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(formValues(form)) });
    activateSession(authentication);
    await loadData();
    $("#auth-error").hidden = true;
  } catch (error) {
    $("#auth-error").textContent = error.message;
    $("#auth-error").hidden = false;
  }
});

$("#show-member-registration").addEventListener("click", () => {
  $("#login-form").hidden = true;
  $("#member-registration-form").hidden = false;
  $("#member-registration-error").hidden = true;
});

$("#show-login").addEventListener("click", () => {
  $("#member-registration-form").hidden = true;
  $("#login-form").hidden = false;
  $("#auth-error").hidden = true;
});

$("#member-registration-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  try {
    const authentication = await api("/api/auth/register", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(formValues(form)) });
    activateSession(authentication);
    await loadData();
  } catch (error) {
    $("#member-registration-error").textContent = error.message;
    $("#member-registration-error").hidden = false;
  }
});

$("#sign-out").addEventListener("click", () => showAuth());

document.querySelectorAll(".nav-link").forEach((link) => link.addEventListener("click", () => navigateTo(link.dataset.page)));
document.querySelectorAll("[data-go]").forEach((button) => button.addEventListener("click", () => navigateTo(button.dataset.go)));
$("#quick-add-task").addEventListener("click", showTaskForm);
$("#board-add-task").addEventListener("click", showTaskForm);
$("#hide-task-form").addEventListener("click", () => { const form = $("#task-form"); if (form) { form.hidden = true; form.reset(); } });
$("#show-project-form").addEventListener("click", () => { $("#project-create-panel").hidden = false; $("#project-form [name=name]").focus(); });
$("#hide-project-form").addEventListener("click", () => { const form = $("#project-form"); if (form) { $("#project-create-panel").hidden = true; form.reset(); } });
$("#project-filter").addEventListener("change", renderBoard);
$("#task-search").addEventListener("input", renderBoard);
$("#test-webhook").addEventListener("click", async () => {
  const url = window.prompt("Введіть URL webhook-endpoint:", "http://localhost:5678/webhook");
  if (!url) return;
  try {
    await api("/api/integrations/webhook/test", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ url }) });
    showNotice("Webhook успішно перевірено.");
  } catch (error) { showNotice(error.message, "error"); }
});
$("#refresh").addEventListener("click", () => Promise.all([loadData(), loadStage4()]).catch((error) => showNotice(error.message, "error")));

$("#admin-user-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  try {
    await api("/api/users", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(formValues(form)) });
    form.reset();
    await loadData();
    navigateTo("admin");
    showNotice("Користувача додано.");
  } catch (error) { showNotice(error.message, "error"); }
});

$("#admin-users").addEventListener("click", async (event) => {
  const saveButton = event.target.closest("[data-save-user]");
  const deleteButton = event.target.closest("[data-delete-user]");
  try {
    if (saveButton) {
      const user = state.users.find((item) => item.id === saveButton.dataset.saveUser);
      if (!user) return;
      const role = $(`[data-user-role="${user.id}"]`).value;
      await api(`/api/users/${user.id}`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ displayName: user.displayName, email: user.email, role }) });
      await loadData();
      navigateTo("admin");
      showNotice("Роль користувача оновлено.");
    } else if (deleteButton) {
      const user = state.users.find((item) => item.id === deleteButton.dataset.deleteUser);
      if (!user || !confirm(`Видалити користувача ${user.displayName}? Цю дію не можна скасувати.`)) return;
      await api(`/api/users/${user.id}`, { method: "DELETE" });
      await loadData();
      navigateTo("admin");
      showNotice("Користувача видалено.");
    }
  } catch (error) { showNotice(error.message, "error"); }
});
$("#project-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const values = formValues(form);
  try { await api("/api/projects", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ ...values, ownerUserId: values.ownerUserId }) }); form.reset(); $("#project-create-panel").hidden = true; await loadData(); showNotice("Проєкт створено."); }
  catch (error) { showNotice(error.message, "error"); }
});
$("#task-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const project = state.projects.find((item) => item.id === $("#project-filter").value) || state.projects[0];
  if (!project) return showNotice("Спершу створіть проєкт.", "error");
  const values = formValues(form);
  const participantIds = new Set([project.ownerUserId, ...(state.projectMembersById[project.id] || []).map((member) => member.userId)]);
  if (values.assigneeUserId && !participantIds.has(values.assigneeUserId)) return showNotice("Спершу додайте виконавця до цього проєкту.", "error");
  try {
    await api("/api/tasks", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ projectId: project.id, title: values.title, status: "Todo", priority: values.priority, assigneeUserId: values.assigneeUserId || null, createdByUserId: project.ownerUserId, dueAtUtc: values.dueAtUtc ? `${values.dueAtUtc}T00:00:00Z` : null }) });
    form.reset(); await loadData(); $("#project-filter").value = project.id; renderBoard(); showNotice("Задачу створено.");
  } catch (error) { showNotice(error.message, "error"); }
});
$("#overview-projects").addEventListener("click", (event) => {
  const projectButton = event.target.closest("[data-select-project]");
  if (!projectButton) return;
  $("#project-filter").value = projectButton.dataset.selectProject;
  renderBoard();
  navigateTo("tasks");
});
$("#projects").addEventListener("click", async (event) => {
  const button = event.target.closest("[data-delete-project]");
  if (!button || !confirm("Видалити проєкт і всі його задачі, коментарі та вкладення?")) return;
  try { await api(`/api/projects/${button.dataset.deleteProject}`, { method: "DELETE" }); await loadData(); showNotice("Проєкт видалено."); }
  catch (error) { showNotice(error.message, "error"); }
});
$("#projects").addEventListener("click", async (event) => {
  const projectButton = event.target.closest("[data-select-project]");
  if (projectButton) {
    $("#project-filter").value = projectButton.dataset.selectProject;
    renderBoard();
    navigateTo("tasks");
    return;
  }
  const addButton = event.target.closest("[data-add-member]");
  const removeButton = event.target.closest("[data-remove-member]");
  try {
    if (addButton) {
      const projectId = addButton.dataset.addMember;
      const userId = $(`[data-member-select="${projectId}"]`).value;
      if (!userId) return showNotice("Оберіть користувача для додавання.", "error");
      await api(`/api/projects/${projectId}/members`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ userId }) });
      await loadData(); showNotice("Учасника додано до проєкту.");
    } else if (removeButton) {
      await api(`/api/projects/${removeButton.dataset.projectId}/members/${removeButton.dataset.removeMember}`, { method: "DELETE" });
      await loadData(); showNotice("Учасника видалено з проєкту.");
    }
  } catch (error) { showNotice(error.message, "error"); }
});
$("#board").addEventListener("click", (event) => { const card = event.target.closest("[data-task]"); if (card) openTask(card.dataset.task).catch((error) => showNotice(error.message, "error")); });
async function changeTaskStatus(status) {
  const task = state.currentTask;
  if (!task) return;
  const buttons = [$("#start-task"), $("#complete-task")];
  buttons.forEach((button) => button.disabled = true);
  try {
    await api(`/api/tasks/${task.id}/status`, { method: "PATCH", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ status }) });
    await loadData();
    await openTask(task.id);
    showNotice(status === "Done" ? "Задачу закрито." : "Задачу взято в роботу.");
  } catch (error) { showNotice(error.message, "error"); }
  finally { buttons.forEach((button) => button.disabled = false); }
}

$("#start-task").addEventListener("click", () => changeTaskStatus("InProgress"));
$("#complete-task").addEventListener("click", () => changeTaskStatus("Done"));
$("#save-task").addEventListener("click", async () => {
  const task = state.currentTask;
  if (!task) return;
  try {
    const dueDate = $("#task-detail-form [name=dueAtUtc]").value;
    await api(`/api/tasks/${task.id}`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ projectId: task.projectId, title: $("#task-detail-form [name=title]").value, description: $("#task-detail-form [name=description]").value || null, status: $("#task-detail-form [name=status]").value, priority: $("#task-detail-form [name=priority]").value, assigneeUserId: $("#task-edit-assignee").value || null, createdByUserId: task.createdByUserId, dueAtUtc: dueDate ? `${dueDate}T00:00:00Z` : null }) });
    $("#task-dialog").close(); await loadData(); showNotice("Задачу оновлено.");
  } catch (error) { showNotice(error.message, "error"); }
});
$("#delete-task").addEventListener("click", async () => {
  if (!state.currentTask || !confirm("Видалити задачу разом із коментарями та вкладеннями?")) return;
  try { await api(`/api/tasks/${state.currentTask.id}`, { method: "DELETE" }); $("#task-dialog").close(); await loadData(); showNotice("Задачу видалено."); }
  catch (error) { showNotice(error.message, "error"); }
});
$("#comment-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  if (!state.currentTask) return;
  const form = event.currentTarget;
  const values = formValues(form);
  try { await api("/api/comments", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ taskItemId: state.currentTask.id, authorUserId: values.authorUserId, body: values.body }) }); form.reset(); await openTask(state.currentTask.id); showNotice("Коментар додано."); }
  catch (error) { showNotice(error.message, "error"); }
});
$("#upload-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  if (!state.currentTask) return;
  const form = event.currentTarget;
  const data = new FormData(form);
  try { await api(`/api/tasks/${state.currentTask.id}/attachments?uploadedByUserId=${encodeURIComponent(data.get("uploadedByUserId"))}`, { method: "POST", body: data }); form.reset(); await openTask(state.currentTask.id); showNotice("Файл завантажено."); }
  catch (error) { showNotice(error.message, "error"); }
});
$("#attachments").addEventListener("click", async (event) => {
  const download = event.target.closest("[data-download-attachment]");
  if (download) {
    event.preventDefault();
    try {
      const token = sessionStorage.getItem("tasktracker.accessToken");
      const response = await fetch(`/api/attachments/${download.dataset.downloadAttachment}/file`, { headers: { Authorization: `Bearer ${token}` } });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      const url = URL.createObjectURL(await response.blob());
      const link = document.createElement("a");
      link.href = url;
      link.download = download.dataset.fileName;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) { showNotice(error.message, "error"); }
    return;
  }
  const button = event.target.closest("[data-delete-attachment]");
  if (!button || !confirm("Видалити файл?")) return;
  try { await api(`/api/attachments/${button.dataset.deleteAttachment}`, { method: "DELETE" }); await openTask(state.currentTask.id); showNotice("Файл видалено."); }
  catch (error) { showNotice(error.message, "error"); }
});

const savedToken = sessionStorage.getItem("tasktracker.accessToken");
try { state.currentUser = JSON.parse(sessionStorage.getItem("tasktracker.user") || "null"); } catch { state.currentUser = null; }
if (savedToken && state.currentUser) {
  $("#auth-screen").hidden = true;
  $("#app-shell").hidden = false;
  loadData().catch((error) => {
    $("#connection").textContent = "API недоступний";
    $("#connection").className = "connection offline";
    showNotice(`Не вдалося завантажити дані: ${error.message}`, "error");
  });
} else showAuth();
