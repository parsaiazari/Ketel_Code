const state = { problems: [], submissions: [], leaderboard: [], courses: [], assignments: [], requests: [], notifications: [], users: [], roles: [], roleFilter: 'all', activeProblem: null, filter: 'همه', token: localStorage.getItem('ketel-token'), user: null };
const fa = n => new Intl.NumberFormat('fa-IR').format(n ?? 0);
const roleNames = { Admin: 'مدیر سیستم', Instructor: 'استاد', TA: 'دستیار آموزشی', Student: 'دانشجو' };
const roleInitial = { Admin: 'مد', Instructor: 'رض', TA: 'سا', Student: 'پا' };
const statusNames = { Pending: 'در صف داوری', Judging: 'در حال داوری', Accepted: 'پذیرفته‌شده', WrongAnswer: 'پاسخ نادرست', CompilationError: 'خطای کامپایل', RuntimeError: 'خطای اجرا', TimeLimitExceeded: 'اتمام زمان', JudgeSystemError: 'خطای سامانه', Submitted: 'ثبت‌شده', UnderReview: 'در حال بررسی', Answered: 'پاسخ داده شد', Approved: 'تأیید شد', Rejected: 'رد شد' };
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;' }[c]));
const statusClass = s => s === 'Accepted' || s === 'Approved' || s === 'Answered' ? 'accepted' : s === 'WrongAnswer' || s.includes('Error') || s === 'TimeLimitExceeded' || s === 'Rejected' ? 'wrong' : 'judging';

document.querySelector('#class-course-create-slot').append(document.querySelector('#create-course-panel'));
document.querySelector('#problem-authoring-slot').append(document.querySelector('#create-problem-panel'));
document.querySelector('#class-assignment-form-slot').append(document.querySelector('#create-assignment-panel'));

async function api(path, options = {}) {
  const headers = { ...(options.headers || {}) };
  if (state.token && !headers.Authorization) headers.Authorization = `Bearer ${state.token}`;
  const r = await fetch('/api/' + path, { ...options, headers });
  const data = r.status === 204 ? null : await r.json();
  if (!r.ok) throw new Error(data?.error || 'خطایی رخ داد');
  return data;
}
function card(p) { const canEdit=['Instructor','TA'].includes(state.user?.role)&&(p.createdById===state.user.id||(state.user?.role==='Instructor'&&state.assignments.some(a=>a.problemIds.includes(p.id))));return `<article class="problem-card" data-problem="${p.id}"><div class="problem-card-top"><span class="problem-symbol">⌘</span><span class="difficulty ${p.difficulty === 'متوسط' ? 'medium' : ''}">${esc(p.difficulty)}</span></div><h3>${esc(p.title)}</h3><p>${esc(p.description)}</p>${(p.tags||[]).length?`<div class="problem-tags">${p.tags.map(t=>`<span>${esc(t)}</span>`).join('')}</div>`:''}<div class="problem-meta"><span>${fa(p.testCount)} تست‌کیس</span><strong>${state.user?.role === 'Student' ? 'حل سؤال ←' : 'سؤال'}</strong></div>${canEdit?`<button class="text-button edit-problem" data-edit-problem="${p.id}">ویرایش مشخصات ←</button>`:''}</article>`; }
function renderProblems() {
  const query = document.querySelector('#problem-search')?.value.trim().toLowerCase() || '';
  const visible = state.problems.filter(p => (state.filter === 'همه' || p.difficulty === state.filter) && (!query || p.title.toLowerCase().includes(query) || p.description.toLowerCase().includes(query) || (p.tags || []).some(tag=>tag.toLowerCase().includes(query))));
  document.querySelector('#featured-problems').innerHTML = state.problems.slice(0, 3).map(card).join('');
  document.querySelector('#all-problems').innerHTML = visible.map(card).join('') || '<div class="empty-state">مسئله‌ای پیدا نشد.</div>';
  document.querySelector('#problem-count').textContent = fa(state.problems.length);
  document.querySelectorAll('[data-problem]').forEach(el => el.onclick = () => openProblem(Number(el.dataset.problem)));
  document.querySelectorAll('.edit-problem').forEach(button=>button.onclick=e=>{e.stopPropagation();beginProblemEdit(Number(button.dataset.editProblem));});
}
function beginProblemEdit(id){const p=state.problems.find(x=>x.id===id),form=document.querySelector('#create-problem-form');if(!p)return;form.dataset.editId=String(id);form.elements.title.value=p.title;form.elements.difficulty.value=p.difficulty;form.elements.description.value=p.description;form.elements.input.value=p.input;form.elements.output.value=p.output;form.elements.tags.value=(p.tags||[]).join(', ');form.elements.timeLimitMs.value=p.timeLimitMs||2000;form.elements.memoryLimitMb.value=p.memoryLimitMb||256;form.elements.isPublic.checked=!!p.isPublic;[...document.querySelector('#problem-languages').options].forEach(o=>o.selected=(p.allowedLanguages||['Python','C++']).includes(o.value));document.querySelector('#problem-save-button').textContent='ذخیرهٔ ویرایش';document.querySelector('#problem-cancel-edit').classList.remove('hidden');showPage('problems');form.scrollIntoView({behavior:'smooth',block:'start'});}
function resetProblemEdit(){const form=document.querySelector('#create-problem-form');delete form.dataset.editId;form.reset();document.querySelector('#problem-save-button').textContent='ثبت مسئله';document.querySelector('#problem-cancel-edit').classList.add('hidden');}
function renderSubmissions() {
  const rows = state.submissions;
  document.querySelector('#submissions-page h1').textContent = ['Instructor','TA'].includes(state.user.role) ? 'ارسال‌های کلاس' : 'ارسال‌های من';
  document.querySelector('#submissions-page .muted').textContent = ['Instructor','TA'].includes(state.user.role) ? 'مشاهدهٔ نتیجه‌ها و روند ارسال دانشجویان کلاس' : 'نتیجه‌ی اجرای کدها و وضعیت داوری';
  document.querySelector('#submission-table').innerHTML = rows.map(s => `<tr><td><b>${esc(s.problemTitle)}</b></td><td>${esc(s.studentName)} · ${esc(s.language)}</td><td>${new Date(s.submittedAt).toLocaleTimeString('fa-IR',{hour:'2-digit',minute:'2-digit'})}</td><td><span class="status ${statusClass(s.status)}">${statusNames[s.status] || esc(s.status)}</span>${s.message ? `<div class="muted" title="${esc(s.message)}">${esc(s.message.slice(0,70))}</div>` : ''}</td><td>${s.status === 'Judging' || s.status === 'Pending' ? '—' : `${fa(s.score)}٪`}</td></tr>`).join('');
  document.querySelector('#recent-list').innerHTML = rows.slice(0, 3).map(s => `<div class="recent-row"><span class="recent-symbol">⌘</span><div class="recent-text"><b>${esc(s.problemTitle)}</b><small>${esc(s.language)} · ${new Date(s.submittedAt).toLocaleTimeString('fa-IR',{hour:'2-digit',minute:'2-digit'})}</small></div><span class="status ${statusClass(s.status)}">${statusNames[s.status] || esc(s.status)}</span></div>`).join('') || '<div class="empty-state">هنوز ارسالی وجود ندارد</div>';
  document.querySelector('#empty-submissions').classList.toggle('hidden', rows.length > 0);
  document.querySelector('#submission-table').closest('.table-scroll').classList.toggle('hidden', rows.length === 0);
  document.querySelector('#stat-submissions').innerHTML = `${fa(rows.length)} <small>ارسال</small>`;
  document.querySelector('#stat-solved').innerHTML = `${fa(rows.filter(s => s.status === 'Accepted').length)} <small>حل‌شده</small>`;
  document.querySelector('#stat-score').innerHTML = `${fa(rows.reduce((n,s)=>n+(s.score||0),0))} <small>امتیاز</small>`;
}
function renderLeaderboard() {
  document.querySelector('#leaderboard-table').innerHTML = state.leaderboard.map((x,i) => `<tr><td><span class="rank ${['first','second','third'][i]||''}">${fa(i+1)}</span></td><td><b>${esc(x.name)}</b></td><td>${fa(x.solved)}</td><td>${fa(x.submissions)}</td><td><b>${fa(x.score)}</b></td></tr>`).join('');
  document.querySelector('#empty-leaderboard').classList.toggle('hidden', state.leaderboard.length > 0);
  document.querySelector('#leaderboard-table').closest('.table-scroll').classList.toggle('hidden', state.leaderboard.length === 0);
  document.querySelector('#stat-rank').textContent = state.leaderboard.length ? 'رتبه ' + fa(1) : '—';
}
function applyRole() {
  const role = state.user.role, roleName = roleNames[role];
  document.querySelectorAll('[data-roles]').forEach(el => el.classList.toggle('hidden', !el.dataset.roles.split(',').includes(role)));
  document.querySelectorAll('.student-only').forEach(el => el.classList.toggle('hidden', role !== 'Student'));
  document.querySelectorAll('.instructor-only').forEach(el => el.classList.toggle('hidden', role !== 'Instructor'));
  document.querySelectorAll('.teacher-ta-only').forEach(el => el.classList.toggle('hidden', !['Instructor','TA'].includes(role)));
  document.querySelector('#browse-btn').classList.toggle('hidden', role !== 'Student');
  document.querySelector('#create-course-panel').classList.toggle('hidden', role !== 'Instructor');
  document.querySelector('#user-name').textContent = state.user.name;
  document.querySelector('#user-name').nextElementSibling.textContent = roleName;
  document.querySelectorAll('.avatar').forEach(el => el.textContent = roleInitial[role]);
  document.querySelector('#top-name').textContent = state.user.name;
  document.querySelector('#top-role').textContent = roleName;
  document.querySelector('#welcome-title').innerHTML = `سلام ${esc(state.user.name)} <span class="wave">✳</span>`;
  document.querySelector('#welcome-subtitle').textContent = ({ Student:'آماده‌ای مسئله‌ی بعدی رو حل کنی؟', Instructor:'کلاس و فعالیت‌های آموزشی خودت را مدیریت کن.', TA:'مسائل و درخواست‌های کلاس تخصیص‌یافته را پیگیری کن.', Admin:'کاربران، نقش‌ها و رخدادهای سامانه را مدیریت کن.' })[role];
}
async function renderRequests() {
  state.requests = await api('requests');
  document.querySelector('#request-list').innerHTML = state.requests.map(r => `<article class="panel request-card"><div class="request-head"><div><span class="status ${statusClass(r.status)}">${statusNames[r.status] || esc(r.status)}</span> <b>${r.kind === 'Clarification' ? 'پرسش ابهام' : 'اعتراض نمره'} #${fa(r.id)}</b></div><small>${esc(r.requesterName)} · ${new Date(r.createdAt).toLocaleDateString('fa-IR')}</small></div><p>${esc(r.text)}</p>${r.response ? `<div class="request-response"><b>پاسخ ${esc(r.reviewerName || '')}:</b> ${esc(r.response)}</div>` : ''}${['Instructor','TA'].includes(state.user.role) && !['Answered','Approved','Rejected'].includes(r.status) ? `<form class="decision-form" data-request-id="${r.id}"><input name="response" placeholder="پاسخ به دانشجو" required>${r.kind==='Regrade'?'<input name="correctedScore" type="number" min="0" max="100" placeholder="نمرهٔ اصلاحی (۰ تا ۱۰۰)">':''}<select name="status"><option value="${r.kind === 'Clarification' ? 'Answered' : 'Approved'}">${r.kind === 'Clarification' ? 'پاسخ داده شد' : 'تأیید اعتراض'}</option><option value="Rejected">رد درخواست</option></select><button class="button primary">ثبت</button></form>` : ''}</article>`).join('') || '<div class="panel empty-state">درخواستی ثبت نشده است.</div>';
  document.querySelectorAll('.decision-form').forEach(form => form.onsubmit = async e => { e.preventDefault(); const data = Object.fromEntries(new FormData(form)); if(data.status!=='Approved'||!data.correctedScore)delete data.correctedScore; else data.correctedScore=Number(data.correctedScore); try { await api(`requests/${form.dataset.requestId}`, { method:'PATCH', headers:{'Content-Type':'application/json'}, body:JSON.stringify(data) }); toast('رسیدگی ثبت شد'); await renderRequests(); } catch (err) { toast(err.message); } });
}
function renderUsers() {
  const roles = ['Admin','Instructor','TA','Student'];
  document.querySelector('#users-table').innerHTML = state.users.filter(u=>state.roleFilter==='all'||u.role===state.roleFilter).map(u => `<tr><td><b>${esc(u.name)}</b></td><td>${esc(u.email)}</td><td>${roleNames[u.role]}</td><td><span class="status ${u.isActive?'accepted':'wrong'}">${u.isActive?'فعال':'غیرفعال'}</span></td><td><select data-user-role="${u.id}" ${!u.isActive?'disabled':''}>${roles.map(role => `<option value="${role}" ${u.role===role?'selected':''}>${roleNames[role]}</option>`).join('')}</select><button class="text-button save-role" data-user-id="${u.id}" ${!u.isActive?'disabled':''}>ذخیره</button></td><td><button class="text-button toggle-user" data-user-id="${u.id}" data-active="${!u.isActive}">${u.isActive?'غیرفعال‌سازی':'فعال‌سازی'}</button></td></tr>`).join('') || '<tr><td colspan="6">کاربری برای این نقش پیدا نشد.</td></tr>';
  document.querySelectorAll('.save-role').forEach(button => button.onclick = async () => { const id=button.dataset.userId, role=document.querySelector(`[data-user-role="${id}"]`).value; try { await api(`users/${id}/role`, { method:'PATCH', headers:{'Content-Type':'application/json'}, body:JSON.stringify({role}) }); toast('نقش کاربر به‌روزرسانی شد'); await loadAdminData(); } catch(e) { toast(e.message); } });
  document.querySelectorAll('.toggle-user').forEach(button => button.onclick = async () => { const isActive=button.dataset.active==='true'; try { await api(`users/${button.dataset.userId}/active`, { method:'PATCH', headers:{'Content-Type':'application/json'}, body:JSON.stringify({isActive}) }); toast(isActive?'حساب فعال شد':'حساب غیرفعال شد'); await loadAdminData(); } catch(e) { toast(e.message); } });
}
async function loadAdminData() {
  state.users = await api('users');
  state.roles = await api('roles');
  renderUsers();
  renderRoles();
  const logs = await api('audit');
  document.querySelector('#audit-table').innerHTML = logs.map(x => `<tr><td>${new Date(x.at).toLocaleString('fa-IR')}</td><td>${esc(x.actorName)}</td><td>${esc(x.action)}</td><td>${esc(x.details)}</td></tr>`).join('');
  document.querySelector('#empty-audit').classList.toggle('hidden', logs.length > 0);
  document.querySelector('#audit-table').closest('.table-scroll').classList.toggle('hidden', logs.length === 0);
}
function renderRoles() {
  document.querySelector('#role-cards').innerHTML = state.roles.map(r=>`<article class="panel role-card"><div class="role-card-head"><span class="role-symbol">${({Admin:'⚙',Instructor:'▤',TA:'✎',Student:'⌘'})[r.role]}</span><span class="role-count">${fa(r.activeUsers)} حساب فعال</span></div><h2>${esc(r.title)}</h2><p>${esc(r.description)}</p><div class="role-permissions">${r.permissions.map(x=>`<span>✓ ${esc(x)}</span>`).join('')}</div><button class="button role-manage" data-role-key="${r.role}">مدیریت اعضای نقش ←</button></article>`).join('');
  document.querySelectorAll('.role-manage').forEach(button=>button.onclick=()=>{state.roleFilter=button.dataset.roleKey;document.querySelector('#user-role-filter').value=state.roleFilter;renderUsers();showPage('users');});
}
async function renderNotifications() {
  state.notifications = await api('notifications');
  document.querySelector('#notification-list').innerHTML = state.notifications.map(n=>`<article class="panel request-card notification-card ${n.isRead?'read':''}"><div class="request-head"><b>${esc(n.title)}</b><small>${new Date(n.createdAt).toLocaleString('fa-IR')}</small></div><p>${esc(n.message)}</p>${n.isRead?'':'<button class="text-button mark-read" data-notification-id="'+n.id+'">خواندم</button>'}</article>`).join('') || '<div class="panel empty-state">اعلانی وجود ندارد.</div>';
  document.querySelectorAll('.mark-read').forEach(button=>button.onclick=async()=>{try{await api(`notifications/${button.dataset.notificationId}/read`,{method:'PATCH'});await renderNotifications();}catch(e){toast(e.message);}});
}
async function loadTeachingData() {
  state.courses = await api('courses');
  const courseOptions = state.courses.map(c => `<option value="${c.id}">${esc(c.name)} (${esc(c.code)})</option>`).join('');
  document.querySelector('#assignment-course').innerHTML = courseOptions;
  document.querySelector('#leaderboard-course').innerHTML = courseOptions;
  const accessibleAssignments = state.assignments.filter(a=>state.courses.some(c=>c.id===a.courseId));
  document.querySelector('#similarity-assignment').innerHTML = accessibleAssignments.map(a=>`<option value="${a.id}">${esc(a.title)} · ${esc(state.courses.find(c=>c.id===a.courseId)?.name||'')}</option>`).join('') || '<option value="">ابتدا تکلیف منتشر کنید</option>';
  document.querySelector('#leaderboard-assignment').innerHTML=accessibleAssignments.map(a=>`<option value="${a.id}">${esc(a.title)} · ${esc(state.courses.find(c=>c.id===a.courseId)?.name||'')}</option>`).join('')||'<option value="">تکلیفی وجود ندارد</option>';
  const tas = state.user.role === 'Instructor' ? await api('teaching-assistants') : [];
  const rosterCards = await Promise.all(state.courses.map(async c=>{
    const details=await api(`courses/${c.id}/details`);
    return `<button class="panel class-card class-open-button" data-open-course="${c.id}"><span class="class-card-title"><span><small>${details.instructor?`استاد: ${esc(details.instructor.name)}`:''}</small><b>${esc(c.name)}</b></span><span class="class-code">کد <b>${esc(c.code)}</b></span></span><span class="class-card-summary"><span>${fa(details.members.length+1)} عضو</span><span>${fa(details.assignments.length)} تکلیف</span><strong>بازکردن کلاس ←</strong></span></button>`;
  }));
  document.querySelector('#course-list').innerHTML = rosterCards.join('') || '<small>کلاسی در دسترس نیست</small>';
  document.querySelectorAll('.class-open-button').forEach(button=>button.onclick=()=>openCourseDetails(Number(button.dataset.openCourse)));
  document.querySelector('#assignment-problems').innerHTML = state.problems.map(p => `<option value="${p.id}">${esc(p.title)}</option>`).join('');
  document.querySelector('#review-submission').innerHTML=state.submissions.map(s=>`<option value="${s.id}">#${fa(s.id)} · ${esc(s.studentName)} · ${esc(s.problemTitle)}</option>`).join('')||'<option value="">ارسالی وجود ندارد</option>';
  await loadLeaderboard();
}
async function openCourseDetails(courseId) {
  const details=await api(`courses/${courseId}/details`), c=details.course;
  state.activeCourseId=courseId;
  document.querySelector('#class-detail-title').textContent=c.name;
  document.querySelector('#class-detail-subtitle').textContent=`کد عضویت ${c.code} · استاد: ${details.instructor?.name||'—'}`;
  const assignmentSelect=document.querySelector('#assignment-course');
  assignmentSelect.innerHTML=`<option value="${c.id}">${esc(c.name)}</option>`;assignmentSelect.value=String(c.id);
  const tas=state.user.role==='Instructor'?await api('teaching-assistants'):[];
  const roleTitle={Instructor:'استاد',TA:'دستیار آموزشی',Student:'دانشجو'};
  const memberRow=u=>`<li class="detail-member"><div><b>${esc(u.name)}</b><small>${esc(u.email)}</small></div><span class="member-role">${roleTitle[u.role]||esc(u.role)}</span>${state.user.role==='Instructor'&&u.role!=='Instructor'?`<button class="text-button remove-course-member" data-member-id="${esc(u.id)}">حذف از کلاس</button>`:''}</li>`;
  const assignmentBlocks=details.assignments.map(({assignment:a,problems})=>`<article class="class-task"><div class="class-task-head"><div><b>${esc(a.title)}</b><small>شروع ${new Date(a.startsAt).toLocaleDateString('fa-IR')} · مهلت ${new Date(a.dueAt).toLocaleDateString('fa-IR')}</small></div><button class="text-button task-ranking" data-assignment-id="${a.id}">رتبه‌بندی این تکلیف</button></div>${a.description?`<p>${esc(a.description)}</p>`:''}<div class="class-task-problems">${problems.map(p=>`<button class="text-button class-question" data-problem-id="${p.id}" data-assignment-id="${a.id}">${esc(p.title)} · ${esc(p.difficulty)} · ${fa(p.testCount)} تست ←</button>`).join('')||'<small class="class-empty">سؤالی به این تکلیف متصل نیست.</small>'}</div></article>`).join('')||'<div class="panel empty-state">هنوز تکلیفی در این کلاس منتشر نشده است.</div>';
  document.querySelector('#class-detail-body').innerHTML=`<div class="class-detail-grid"><section class="panel class-detail-panel"><div class="panel-heading"><div><h3>اعضای کلاس</h3><p>نام، ایمیل و نقش هر عضو</p></div></div><ul class="class-members detail-members">${memberRow(details.instructor)}${details.members.map(memberRow).join('')||'<li>هنوز عضوی ثبت نشده است.</li>'}</ul>${state.user.role==='Instructor'?`<div class="course-admin-actions"><select id="detail-ta-select"><option value="">تخصیص حساب TA…</option>${tas.map(t=>`<option value="${esc(t.id)}">${esc(t.name)}</option>`).join('')}</select><button class="button" id="detail-assign-ta">تخصیص TA به کلاس</button><button class="text-button" id="detail-export-grades">خروجی نمرات CSV</button></div>`:''}</section><section class="panel class-detail-panel"><div class="panel-heading"><div><h3>تکلیف‌ها و سؤال‌ها</h3><p>با انتخاب سؤال، ارسال به همین تکلیف متصل می‌شود.</p></div></div><div class="detail-assignment-list">${assignmentBlocks}</div></section></div>`;
  document.querySelectorAll('.class-question').forEach(button=>button.onclick=()=>openProblem(Number(button.dataset.problemId),state.assignments.find(a=>a.id===Number(button.dataset.assignmentId))));
  document.querySelectorAll('.task-ranking').forEach(button=>button.onclick=async()=>{document.querySelector('#leaderboard-scope').value='assignment';document.querySelector('#leaderboard-assignment').value=button.dataset.assignmentId;await loadLeaderboard();showPage('leaderboard');});
  document.querySelectorAll('.remove-course-member').forEach(button=>button.onclick=async()=>{const person=details.members.find(x=>x.id===button.dataset.memberId);if(!confirm(`عضویت ${person?.name||'این کاربر'} در این کلاس حذف شود؟`))return;try{await api(`courses/${courseId}/members/${encodeURIComponent(button.dataset.memberId)}`,{method:'DELETE'});toast('عضو از کلاس حذف شد');await loadTeachingData();await openCourseDetails(courseId);}catch(err){toast(err.message);}});
  document.querySelector('#detail-assign-ta')?.addEventListener('click',async()=>{const userId=document.querySelector('#detail-ta-select').value;if(!userId)return toast('ابتدا یک حساب با نقش TA انتخاب کنید');try{await api(`courses/${courseId}/tas`,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({userId})});toast('TA به کلاس تخصیص یافت');await openCourseDetails(courseId);await loadTeachingData();}catch(err){toast(err.message);}});
  document.querySelector('#detail-export-grades')?.addEventListener('click',()=>downloadGrades(courseId));
  showPage('class-detail');
}
async function downloadGrades(courseId){try{const response=await fetch(`/api/courses/${courseId}/grades.csv`,{headers:{Authorization:`Bearer ${state.token}`}});if(!response.ok)throw new Error('دریافت خروجی نمرات ناموفق بود');const blob=await response.blob(),url=URL.createObjectURL(blob),a=document.createElement('a');a.href=url;a.download=`ketel-course-${courseId}-grades.csv`;a.click();URL.revokeObjectURL(url);}catch(err){toast(err.message);}}
async function loadLeaderboard(){
  const scope=document.querySelector('#leaderboard-scope').value, courseId=document.querySelector('#leaderboard-course').value, assignmentId=document.querySelector('#leaderboard-assignment').value;
  document.querySelector('#leaderboard-course-field').classList.toggle('hidden',scope==='global');
  document.querySelector('#leaderboard-assignment-field').classList.toggle('hidden',scope!=='assignment');
  let path='leaderboard';
  if(scope==='global')path+='?scope=global';else if(scope==='assignment')path+=`?assignmentId=${encodeURIComponent(assignmentId)}`;else if(courseId)path+=`?courseId=${encodeURIComponent(courseId)}`;
  try{state.leaderboard=await api(path);document.querySelector('#leaderboard-title').textContent=scope==='global'?'رتبه‌بندی تمرین آزاد':'رتبه‌بندی '+(scope==='assignment'?'تکلیف':'کلاس');renderLeaderboard();}catch(err){toast(err.message);}
}
async function refresh() {
  if (!state.token) { document.body.classList.add('logged-out'); document.querySelector('#auth-screen').classList.remove('hidden'); return; }
  try {
    state.user = await api('session').then(x => x.user);
    document.body.classList.remove('logged-out');
    document.querySelector('#auth-screen').classList.add('hidden');
    applyRole();
    state.problems = await api('problems');
    state.courses = await api('courses');
    state.assignments = await api('assignments');
    await renderNotifications();
    renderProblems();
    document.querySelector('#dashboard-assignments').innerHTML = state.assignments.map(a => `<div class="assignment-item"><div class="mini-row"><b>${esc(a.title)}</b><span>مهلت: ${new Date(a.dueAt).toLocaleDateString('fa-IR')}</span><span>${a.isPublished ? 'منتشرشده' : 'پیش‌نویس'}</span></div>${a.description?`<p class="assignment-description">${esc(a.description)}</p>`:''}<div class="assignment-problems">${a.problemIds.map(id=>state.problems.find(p=>p.id===id)).filter(Boolean).map(p=>`<button class="text-button" data-assignment-problem="${p.id}" data-assignment-id="${a.id}">${esc(p.title)} ←</button>`).join('')}</div></div>`).join('') || '<small>تکلیف منتشرشده‌ای وجود ندارد.</small>';
    document.querySelectorAll('[data-assignment-problem]').forEach(button=>button.onclick=()=>openProblem(Number(button.dataset.assignmentProblem),state.assignments.find(a=>a.id===Number(button.dataset.assignmentId))));
    if (state.user.role !== 'Admin') { state.submissions = await api('submissions'); renderSubmissions(); }
    if (['Instructor','TA','Student'].includes(state.user.role)) await loadTeachingData();
    if (['Instructor','TA','Student'].includes(state.user.role)) await renderRequests();
    if (state.user.role === 'Admin') await loadAdminData();
  } catch (e) { if (e.message.includes('وارد حساب')) { state.token=null; localStorage.removeItem('ketel-token'); document.body.classList.add('logged-out'); document.querySelector('#auth-screen').classList.remove('hidden'); } else toast(e.message); }
}
function showPage(name) { const page=document.querySelector(`#${name}-page`); if (!page) return; document.querySelectorAll('.page').forEach(x => x.classList.add('hidden')); page.classList.remove('hidden'); document.querySelectorAll('.nav-item').forEach(x => x.classList.toggle('active', x.dataset.page === name)); document.querySelector('#crumb').textContent = ({ overview:'نمای کلی', classes:'کلاس‌های من', 'class-detail':'جزئیات کلاس', problems:'بانک سؤال‌ها', submissions:'ارسال‌ها', leaderboard:'رتبه‌بندی', 'teaching-tools':'ابزار آموزشی', requests:'درخواست‌های آموزشی', users:'کاربران و نقش‌ها', roles:'مدیریت نقش‌ها', audit:'سوابق ممیزی', notifications:'اعلان‌ها' })[name]; }
function openProblem(id, assignment = null) { const p = state.problems.find(x => x.id === id); if (!p) return; state.activeProblem = p; state.activeAssignment = assignment; const canSubmit=state.user?.role==='Student'; document.querySelector('#modal-title').textContent = p.title; document.querySelector('#modal-difficulty').textContent = `مسئله‌ی ${p.difficulty}${assignment ? ' · تکلیف: '+assignment.title : ''}`; document.querySelector('#modal-description').textContent = p.description; document.querySelector('#modal-input').textContent = p.input; document.querySelector('#modal-output').textContent = p.output; document.querySelector('.editor-heading').classList.toggle('hidden',!canSubmit); document.querySelector('.code-editor').classList.toggle('hidden',!canSubmit); document.querySelector('.modal-footer').classList.toggle('hidden',!canSubmit); document.querySelector('#code').value = document.querySelector('#language').value === 'Python' ? 'a, b = map(int, input().split())\nprint(a + b)' : '#include <iostream>\nusing namespace std;\nint main() {\n    int a, b; cin >> a >> b;\n    cout << a + b;\n}'; document.querySelector('#submit-error').classList.add('hidden'); document.querySelector('#problem-modal').classList.remove('hidden'); }
function toast(text) { const el = document.querySelector('#toast'); el.textContent = text; el.classList.remove('hidden'); clearTimeout(window.toastTimer); window.toastTimer = setTimeout(() => el.classList.add('hidden'), 2800); }

document.querySelector('#nav').addEventListener('click', e => { const b = e.target.closest('[data-page]'); if (b) showPage(b.dataset.page); });
document.body.addEventListener('click', e => { const go = e.target.closest('[data-go]'); if (go) showPage(go.dataset.go); if (e.target.matches('[data-close]')) document.querySelector('#problem-modal').classList.add('hidden'); if (e.target.id === 'browse-btn') showPage('problems'); });
document.querySelector('#back-to-classes').onclick=()=>showPage('classes');
document.querySelector('#leaderboard-scope').onchange=loadLeaderboard;
document.querySelector('#leaderboard-course').onchange=loadLeaderboard;
document.querySelector('#leaderboard-assignment').onchange=loadLeaderboard;
document.querySelector('#create-user-form').onsubmit = async e => { e.preventDefault(); const data=Object.fromEntries(new FormData(e.currentTarget)); try { const created=await api('users',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)}); toast(`حساب ${created.name} ساخته شد`); e.currentTarget.reset(); await loadAdminData(); } catch(err) { toast(err.message); } };
document.querySelector('#user-role-filter').onchange=e=>{state.roleFilter=e.target.value;renderUsers();};
document.querySelector('#join-course-form').onsubmit = async e => { e.preventDefault(); const data=Object.fromEntries(new FormData(e.currentTarget)); try { const course=await api('courses/join',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)}); toast(`عضویت در ${course.name} انجام شد`); e.currentTarget.reset(); await refresh(); } catch(err) { toast(err.message); } };
document.querySelector('#problem-search').addEventListener('input', renderProblems);
document.querySelectorAll('.filter-tab').forEach(b => b.onclick = () => { state.filter=b.dataset.filter; document.querySelectorAll('.filter-tab').forEach(x=>x.classList.toggle('selected',x===b)); renderProblems(); });
document.querySelector('#language').addEventListener('change', () => { if (state.activeProblem) openProblem(state.activeProblem.id,state.activeAssignment); });
document.querySelector('#submit-code').onclick = async () => {
  const button=document.querySelector('#submit-code'), error=document.querySelector('#submit-error'); button.disabled=true; button.textContent='در حال ثبت...'; error.classList.add('hidden');
  try { const submission=await api('submissions',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({problemId:state.activeProblem.id,assignmentId:state.activeAssignment?.id??null,language:document.querySelector('#language').value,code:document.querySelector('#code').value})}); document.querySelector('#problem-modal').classList.add('hidden'); showPage('submissions'); toast('کد ثبت شد و برای داوری رفت'); await refresh(); }
  catch(e) { error.textContent=e.message; error.classList.remove('hidden'); }
  finally { button.disabled=false; button.innerHTML='ارسال برای داوری <span>↗</span>'; }
};
document.querySelector('#create-course-form').onsubmit = async e => { e.preventDefault(); const data=Object.fromEntries(new FormData(e.currentTarget)); try { const course=await api('courses',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)}); toast(`کلاس ساخته شد؛ کد عضویت ${course.code}`); e.currentTarget.reset(); await loadTeachingData(); } catch(err) { toast(err.message); } };
document.querySelector('#create-problem-form').onsubmit = async e => { e.preventDefault(); const form=e.currentTarget, f=Object.fromEntries(new FormData(form)); const inputs=f.input.split(/\r?\n/), outputs=f.output.split(/\r?\n/); if(inputs.length!==outputs.length) return toast('تعداد خطوط ورودی و خروجی تست‌ها باید برابر باشد'); if(inputs.some((x,i)=>!x.trim()||!outputs[i].trim())) return toast('هر ردیف تست باید ورودی و خروجی داشته باشد'); const tests=inputs.map((input,i)=>({input:input+'\n',expected:outputs[i]})); const allowedLanguages=[...document.querySelector('#problem-languages').selectedOptions].map(x=>x.value); const data={...f,input:inputs[0],output:outputs[0],tests,tags:(f.tags||'').split(',').map(x=>x.trim()).filter(Boolean),allowedLanguages,isPublic:form.elements.isPublic.checked,timeLimitMs:Number(f.timeLimitMs),memoryLimitMb:Number(f.memoryLimitMb)}; const editing=form.dataset.editId; try { await api(editing?`problems/${editing}`:'problems',{method:editing?'PUT':'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)}); toast(editing?'تغییرات مسئله ذخیره شد':`${fa(tests.length)} تست‌کیس ثبت شد`); resetProblemEdit(); await refresh(); } catch(err) { toast(err.message); } };
document.querySelector('#problem-cancel-edit').onclick=resetProblemEdit;
document.querySelector('#create-assignment-form').onsubmit = async e => { e.preventDefault(); const f=new FormData(e.currentTarget); const courseId=Number(f.get('courseId')),problemIds=[...document.querySelector('#assignment-problems').selectedOptions].map(x=>Number(x.value)); const data={courseId,title:f.get('title'),description:f.get('description'),startsAt:new Date(f.get('startsAt')).toISOString(),dueAt:new Date(f.get('dueAt')).toISOString(),problemIds,latePenaltyPercent:Number(f.get('latePenaltyPercent')),maxSubmissions:Number(f.get('maxSubmissions'))}; try { await api('assignments',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)}); toast('تکلیف در کلاس منتشر شد'); e.currentTarget.reset(); await refresh(); await openCourseDetails(courseId); } catch(err) { toast(err.message); } };
document.querySelector('#similarity-form').onsubmit = async e => { e.preventDefault(); const f=Object.fromEntries(new FormData(e.currentTarget)); const assignment=state.assignments.find(a=>a.id===Number(f.assignmentId)); if(!assignment)return toast('تکلیفی برای تحلیل انتخاب نشده است'); try { const rows=await api('similarity',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({courseId:assignment.courseId,assignmentId:assignment.id,threshold:Number(f.threshold)})}); document.querySelector('#similarity-results').innerHTML=rows.map(x=>`<div class="mini-row">${esc(x.firstStudent)} و ${esc(x.secondStudent)}: <b>${fa(x.percent)}٪</b></div>`).join('') || '<small>جفت مشابهی بالاتر از آستانه پیدا نشد.</small>'; } catch(err) { toast(err.message); } };
document.querySelector('#review-form').onsubmit = async e => { e.preventDefault(); const f=Object.fromEntries(new FormData(e.currentTarget)); try { await api('reviews',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({submissionId:Number(f.submissionId),comment:f.comment})}); toast('بازبینی ثبت شد'); e.currentTarget.reset(); } catch(err) { toast(err.message); } };
document.querySelector('#request-kind').onchange = e => document.querySelector('#request-submission-field').classList.toggle('hidden',e.target.value!=='Regrade');
document.querySelector('#request-form').onsubmit = async e => { e.preventDefault(); const f=Object.fromEntries(new FormData(e.currentTarget)); const data={kind:f.kind,text:f.text,submissionId:f.submissionId?Number(f.submissionId):null,problemId:null}; try { await api('requests',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)}); toast('درخواست برای استاد و TA ارسال شد'); e.currentTarget.reset(); document.querySelector('#request-submission-field').classList.add('hidden'); await renderRequests(); } catch(err) { toast(err.message); } };
document.querySelector('#code').addEventListener('keydown',e=>{if(e.key==='Tab'){e.preventDefault();const t=e.currentTarget,start=t.selectionStart;t.setRangeText('    ',start,t.selectionEnd,'end');}});
document.querySelector('#login-form').onsubmit = async e => {
  e.preventDefault(); const form=e.currentTarget, error=document.querySelector('#login-error'), data=Object.fromEntries(new FormData(form));
  try { const result=await api('auth/login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)}); state.token=result.token; localStorage.setItem('ketel-token',state.token); error.classList.add('hidden'); form.reset(); await refresh(); }
  catch(err) { error.textContent=err.message; error.classList.remove('hidden'); }
};
document.querySelectorAll('[data-demo-email]').forEach(button=>button.onclick=()=>{document.querySelector('#login-form [name=email]').value=button.dataset.demoEmail;document.querySelector('#login-form [name=password]').value='KetelDemo#2026';});
document.querySelector('#logout').onclick=()=>{state.token=null;state.user=null;localStorage.removeItem('ketel-token');document.body.classList.add('logged-out');document.querySelector('#auth-screen').classList.remove('hidden');};
refresh();
setInterval(async () => { if (!state.token || !state.user || state.user.role === 'Admin') return; try { state.submissions = await api('submissions'); renderSubmissions(); if(!document.querySelector('#leaderboard-page').classList.contains('hidden'))await loadLeaderboard(); } catch { /* session may be expiring */ } }, 3000);
