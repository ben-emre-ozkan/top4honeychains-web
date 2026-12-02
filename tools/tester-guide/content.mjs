// The Turkish text of the field-test documents (no real data here: names, codes and passwords come from the inputs at run time).
// Screen and button names are written exactly as on the Turkish pages of release 1.1.2 (Resources/SharedResource.tr.resx, Views/);
// the order of the steps follows tools/live-like/walk.mjs.

// ---------------------------------------------------------------- shared vocabulary
const ROLE_TR = {
    'Beekeeper registration officer': 'Arıcı Kayıt Görevlisi', 'Beekeeper (portal)': 'Arıcı (portal hesabı)',
    'Reception (sample acceptance) officer': 'Numune kabul sorumlusu', 'Quality Assurance Officer': 'Kalite Güvence Sorumlusu',
    'Analyst': 'Analist', 'Laboratory manager': 'Laboratuvar müdürü', 'Staff': 'Personel', 'Consumer': 'Tüketici',
    'Compliance Officer': 'Uyum Sorumlusu', 'Organization administrator': 'Kurum yöneticisi', 'Field inspector': 'Saha denetçisi'
};
const roleTr = r => ROLE_TR[r] ?? r;
const orgTr = o => !o || o === '-' ? '–' : o.replace(/^registered by (.+)$/, '$1 kaydı');

// English suggested values (docs/partner-test/values.json, TestSetCast.json) as typed on the Turkish pages
const TEXT_TR = {
    'Yes': 'Evet', 'No': 'Hayır', 'Typical colour, aroma and taste': 'Kendine özgü renk, koku ve tat',
    'Dark amber, typical bitter chestnut taste and smell': 'Koyu kehribar renkli, kestaneye özgü buruk tat ve koku',
    'Correct fill level': 'Dolum seviyesi doğru', '{country}': 'Türkiye', '{botanical}': 'Kestane (Castanea sativa)',
    'Consistent with the lab report': 'Laboratuvar raporuyla tutarlı', 'Glass jar, metal lid': 'Cam kavanoz, metal kapak',
    'Clean': 'Temiz', 'Intact': 'Sağlam', 'Hot water and scraping': 'Sıcak su ve kazıma',
    'Drinking-water quality, checked yearly': 'İçme suyu kalitesinde, yılda bir kontrol', 'Monitored weekly': 'Haftalık izleniyor'
};
const tr = v => TEXT_TR[v] ?? (/^-?\d+(\.\d+)?$/.test(String(v)) ? String(v).replace('.', ',') : String(v));

const CCP1 = [['Moisture', 'Nem'], ['HMF', 'HMF'], ['Diastase', 'Diastaz'], ['C4 Sugar', 'C4 Şekeri'], ['Sucrose', 'Sakkaroz'], ['Glikoz', 'Glikoz'],
    ['Fruktoz', 'Fruktoz'], ['Maltoz', 'Maltoz'], ['Pesticides', 'Pestisitler'], ['Antibiotics', 'Antibiyotikler'], ['Naphthalene', 'Naftalin'],
    ['Electrical Conductivity', 'Elektriksel İletkenlik'], ['Proline', 'Prolin'], ['pH', 'pH'], ['Free Acidity', 'Serbest Asitlik'],
    ['Insoluble Matter', 'Suda Çözünmeyen Madde'], ['Sensory Analysis', 'Duyusal Analiz']];
const SHEET = [
    ['KKN 7', [['CCP 7|Net weight', 'Net ağırlık (g)'], ['CCP 7|Visual Inspection', 'Görsel Kontrol'], ['CCP 7|Is there any physical residue in the jar? (glass fragments etc.)', 'Kavanozda fiziksel kalıntı var mı?']]],
    ['KKN 8', [['CCP 8|Origin', 'Menşe'], ['CCP 8|Botanical source', 'Bitkisel kaynak'], ['CCP 8|Analytical consistency', 'Analitik tutarlılık']]],
    ['KKN 9', [['CCP 9|Material type', 'Malzeme türü'], ['CCP 9|Cleanliness', 'Temizlik'], ['CCP 9|Physical durability', 'Fiziksel dayanıklılık']]],
    ['KKN 10', [['CCP 10|Temperature', 'Sıcaklık (°C)'], ['CCP 10|Relative Humidity', 'Bağıl Nem (%)'], ['CCP 10|Are the jars kept in the dark?', 'Kavanozlar karanlıkta muhafaza ediliyor mu?']]]
];
const CONTACT = 'Sorun ya da önerileriniz için: Emre Özkan (emre.ozkan@isikun.edu.tr)';

// the people of the chain, found by role and organization in the logins file
function cast(d) {
    const by = (role, org) => {
        const a = d.accounts.find(x => x.role === role && (!org || x.org.includes(org)));
        if (!a) throw new Error(`no account with the role ${role}${org ? ' at ' + org : ''}`);
        return a;
    };
    const consumer = d.accounts.find(a => a.user === d.set.consumerUser);
    if (!consumer) throw new Error('no account for the consumer ' + d.set.consumerUser);
    return {
        reg: by('Beekeeper registration officer'), sao: by('Reception (sample acceptance) officer', 'Arıcılar Birliği'),
        qa: by('Quality Assurance Officer', 'Arıcılar Birliği'), analyst: by('Analyst'), labManager: by('Laboratory manager'),
        staff: by('Staff', 'Arıcılar Birliği'), shop: by('Staff', 'Market'), shopQa: by('Quality Assurance Officer', 'Market'),
        portal: by('Beekeeper (portal)'), orgAdmin: by('Organization administrator', 'Arıcılar Birliği'), consumer
    };
}

// the set's own numbers
function plan(d) {
    const s = d.set, b = s.bee;
    const assoc = d.accounts.find(a => /Arıcılar Birliği/.test(a.org))?.org ?? 'TEST Şile Arıcılar Birliği';
    const lab = d.accounts.find(a => a.role === 'Analyst')?.org ?? 'TEST Anadolu Gıda Analiz Laboratuvarı';
    const market = d.accounts.find(a => a.role === 'Staff' && /Market/.test(a.org))?.org ?? 'TEST Çarşı Market';
    return {
        assoc, lab, market,
        inboxFor: `${d.inbox}?to=${b.digits}`,
        report: `TEST-AGA-2026-S${s.n}`,
        batch: `TEST Şile Kestane Balı – Set ${s.n}`,
        ship: '20',
        c1: { net: '23,8', gross: '25,2', jar: s.labels[0], counter: s.labels[1], closing: s.labels[2] },
        c2: { net: '21,6', gross: '39,6', jar: s.labels[3], counter: s.labels[4], closing: s.plastics[0] },
        spareLabels: s.labels.slice(5), sparePlastics: s.plastics.slice(1)
    };
}

const LOT = '<span class="lot">#…</span>';

// ================================================================ A. the tester guide (one set)
export function renderGuide(d, h) {
    const s = d.set, b = s.bee, c = cast(d), p = plan(d);
    const { ui, val, code, msg, arrow, esc, link } = h;
    const LBL = { click: 'Tıkla', type: 'Yaz', sms: 'SMS', see: 'Gör', next: 'Sonra', why: 'Neden', warn: 'Dikkat' };
    const LBLCLS = { click: 'click', type: 'type', sms: 'sms', see: 'see', next: 'next', why: 'why', warn: 'warn' };
    const who = (a, extra = '') => `<div class="who">Giriş: <b>${esc(a.user)}</b>${h.copy(a.user)} · Şifre: ${h.pw(a.user)} <em>${esc(roleTr(a.role))} · ${esc(orgTr(a.org))}${extra ? ' · ' + extra : ''}</em></div>`;
    const row = (k, html) => `<div class="row"><span class="lbl ${LBLCLS[k]}">${LBL[k]}</span>${/^<(ul|div|table)/.test(html) ? `<div>${html}</div>` : `<p>${html}</p>`}</div>`;
    const step = (id, title, whoHtml, rows) => `
        <li class="step"><div class="chk"><input type="checkbox" id="s${id.replace('.', '-')}" aria-label="Adım ${id}"><span>${id}</span></div><div class="body">
          <h3>${title}</h3>
          ${whoHtml}
          ${rows.map(([k, v]) => row(k, v)).join('\n          ')}
        </div></li>`;
    const act = (n, id, short, title, lead, min, steps) => `
    <section class="act" id="${id}" data-act="${n} · ${esc(short)}" data-min="${min}">
      <div class="act-head"><div class="hex">${n}</div><div class="act-title"><h2>${title}</h2><p>${lead}</p><div class="tags"><span class="tag min">≈ ${min} dk</span></div></div></div>
      <ol class="steps">${steps.join('')}
      </ol>
    </section>`;
    const signIn = `${link(d.base + '/Account/Login')}`;
    const inboxLink = link(p.inboxFor, p.inboxFor.replace(/^https:\/\//, ''));

    // ---- accounts (login order; the chain and this set's consumer first, the others folded)
    const chainUsers = new Set([c.reg, c.sao, c.qa, c.analyst, c.labManager, c.staff, c.shop, c.shopQa, c.consumer].map(a => a.user));
    const loginRow = a => `<tr><td class="mono">${esc(a.user)}${h.copy(a.user)}</td><td class="pwcell">${h.pw(a.user)}</td><td>${esc(a.person)}</td><td>${esc(orgTr(a.org))}</td><td>${esc(roleTr(a.role))}</td></tr>`;
    const chain = d.accounts.filter(a => chainUsers.has(a.user));
    const others = d.accounts.filter(a => !chainUsers.has(a.user) && a.set == null);
    const loginTable = rows => `<div class="scroll"><table class="logins"><thead><tr><th>Kullanıcı adı</th><th>Şifre</th><th>Kişi</th><th>Kurum</th><th>Rol</th></tr></thead><tbody>${rows.map(loginRow).join('')}</tbody></table></div>`;
    const drawer = `<h2>Girişler</h2><div class="scroll"><table class="logins"><tbody>${chain.map(a => `<tr><td class="mono">${esc(a.user)}${h.copy(a.user)}</td><td class="pwcell">${h.pw(a.user)}</td><td>${esc(roleTr(a.role))} · ${esc(orgTr(a.org))}</td></tr>`).join('')}</tbody></table></div>
      <p>Giriş adresi: ${esc(d.base)}/Account/Login · ${ui('Kullanıcı Adı')}, ${ui('Şifre')}, ${ui('Giriş Yap')}. Çıkış: Sağ üstteki baş harfler ${arrow} ${ui('Çıkış Yap')}. Esc bu paneli kapatır.</p>`;

    const codes = [
        ['Kaydedeceğiniz arıcı', b.name], ['Doğum tarihi', b.birthTr], ['İşletme tanımlama numarası', b.registry], ['Arıcının telefonu', b.phone],
        ['Arılık', `${b.province} / ${b.district} / ${b.locality} · ${b.hives} kovan`], ['Mühür etiketleriniz', `${s.labels[0]} – ${s.labels.at(-1)}`],
        ['Plastik mühürleriniz', `${s.plastics[0]} – ${s.plastics.at(-1)}`], ['Birliğin kabı', s.box], ['Rapor numarası', p.report],
        ['Parti adı', p.batch], ['Tüketici hesabınız', c.consumer.user]
    ];

    const hero = `
    <div class="hero">
      <div class="eyebrow">Saha testi · Set ${s.n} · canlı site · Türkçe ekran</div>
      <h1>Balın yolculuğu, baştan sona</h1>
      <p>Bu rehberle TOP4HoneyChains'in bütün zincirini tek başınıza yürürsünüz: Yeni bir arıcıyı kaydedersiniz, balı birliğe teslim edersiniz, laboratuvar test eder, birlik paketleyip markete gönderir, sonunda tüketici olarak balı kaydedip birliğe yazarsınız. Her adımda o rolün hesabıyla giriş yaparsınız. Ekrandaki düğme ve alan adları burada ${ui('böyle')} ve ekrandaki gibi yazılıdır.</p>
      <p class="total" id="total"></p>
      <div class="setA">${codes.map(([k, v]) => `<div><small>${esc(k)}</small><b>${esc(v)}</b></div>`).join('')}</div>
      <div class="lotbox"><label for="lot-hero">Lot numaranız</label><input class="lot-input" id="lot-hero" inputmode="numeric" placeholder="ör. 412" aria-describedby="lot-help"><span class="setnote" id="lot-help">Teslimattan sonra (2.1) yazın; rehberdeki <span class="lot">#…</span> yerlerine geçer.</span></div>
    </div>`;

    const start = `
    <section class="panel" id="start" data-act="Başlarken" data-min="ref">
      <h2>Başlarken</h2>
      <p>TOP4HoneyChains, balın arılıktan rafa kadar yolculuğunu kayıt altına alan bir izlenebilirlik platformudur. Her adımı o işi yapan kurum girer, kritik kayıtları başka bir kişi onaylar (dört göz) ve tüketici kavanozdaki QR kodla balın hikâyesini okur.</p>
      <ul class="plain">
        <li><b>Canlı site, test verisi.</b> Adres: ${link(d.base)}. Kurumların adı TEST ile başlar; test hesabıyla girdiğinizde her sayfanın üstünde kırmızı bir TEST şeridi görünür. Bu kayıtlar gerçek bal değildir.</li>
        <li><b>Giriş.</b> ${signIn} sayfasında ${ui('Kullanıcı Adı')} ve ${ui('Şifre')}, sonra ${ui('Giriş Yap')}. Başka bir hesaba geçmek için sağ üstteki baş harflere tıklayıp ${ui('Çıkış Yap')}. Giriş sayfası ${msg('Bu tarayıcıda … olarak giriş yapılmış durumda.')} derse ${ui('Çıkış yap ve başka biri olarak gir')}.</li>
        <li><b>Dil.</b> Ekran İngilizce açılırsa sağ üstteki dil düğmesinden Türkçe'yi seçin; seçim o tarayıcıda kalır.</li>
        <li><b>İlk girişte.</b> ${ui('Kısa bir tur')} açılırsa okuyun ya da ${ui('Turu atla')}. Sarı bant ${msg('Lütfen aydınlatma metnini okuyun ve okuduğunuzu onaylayın.')} çıkarsa ${ui('Oku ve onayla')}.</li>
        <li><b>SMS kodları.</b> Test numaralarına (+90 512 000 …) giden SMS hiçbir telefona gitmez; sitenin test SMS gelen kutusunda görünür: ${link(d.inbox)}. Kutuyu açmak için bir test hesabıyla giriş yapmış olmanız yeter: Aynı tarayıcıda yeni bir sekme açın ya da kırmızı TEST şeridindeki ${ui('Test SMS gelen kutusu')} bağlantısına tıklayın. Arıcınızın numarasına süzülmüş hâli: ${inboxLink}. Sayfa 15 saniyede bir yenilenir, en yeni mesaj en üsttedir.</li>
        <li><b>Laboratuvar için bir PDF.</b> 3.2'de rapor olarak bir PDF yüklenir: Bu rehberle gelen <b>TOP4-ornek-laboratuvar-raporu.pdf</b> dosyasını kullanın. Bu rehberin PDF'ini yüklemeyin: İçinde şifreler var.</li>
        <li><b>Başkaları da test ediyor.</b> Aynı hesaplarla başka test edenler de aynı anda çalışıyor. Listelerde hep kendi kayıtlarınızı seçin: Arıcınız ${esc(b.name)}, arılığınız ${esc(b.locality)}, lot numaranız ${LOT} ve partiniz ${esc(p.batch)}. Başka birinin kaydını onaylamayın.</li>
      </ul>
      <h3 class="order-h">Roller, bir satırda</h3>
      <ul class="roles">
        <li><b>${esc(c.reg.user)}</b>: ${esc(roleTr(c.reg.role))} (${esc(orgTr(c.reg.org))}). Arıcıyı kaydeder.</li>
        <li><b>${esc(c.sao.user)}</b>: ${esc(roleTr(c.sao.role))} (${esc(orgTr(c.sao.org))}). Teslimatı, numuneleri ve KKN 0'ı girer.</li>
        <li><b>${esc(c.qa.user)}</b>: ${esc(roleTr(c.qa.role))} (${esc(orgTr(c.qa.org))}). Birliğin kayıtlarını onaylar, balı paketlemeye hazır işaretler, partiyi kesinleştirir, tüketiciye yanıt verir.</li>
        <li><b>${esc(c.analyst.user)}</b>: ${esc(roleTr(c.analyst.role))} (${esc(orgTr(c.analyst.org))}). Kavanozları kabul eder, karışım numunesini yapar, sonuçları girer.</li>
        <li><b>${esc(c.labManager.user)}</b>: ${esc(roleTr(c.labManager.role))} (${esc(orgTr(c.labManager.org))}). Laboratuvar raporunu onaylar.</li>
        <li><b>${esc(c.staff.user)}</b>: ${esc(roleTr(c.staff.role))} (${esc(orgTr(c.staff.org))}). Partiyi açar, kapları boşaltır, kontrol formunu girer, kesinleştirme ister, markete sevk eder.</li>
        <li><b>${esc(c.shop.user)}</b>: ${esc(roleTr(c.shop.role))} (${esc(orgTr(c.shop.org))}). Sevkiyatı teslim alır, depolama koşullarını girer.</li>
        <li><b>${esc(c.shopQa.user)}</b>: ${esc(roleTr(c.shopQa.role))} (${esc(orgTr(c.shopQa.org))}). Depolama kaydını onaylar.</li>
        <li><b>${esc(c.consumer.user)}</b>: Tüketici (${esc(c.consumer.person)}). Balı kaydeder, birliğe geri bildirim yazar.</li>
      </ul>
      <p class="order-p">Bu zincirde platform yöneticisi gerektiren bir adım yok. Böyle bir şey gerekirse (ör. onaylanmış bir değerin düzeltilmesi) bunu testi düzenleyenler yapar.</p>
    </section>`;

    const accountsPanel = `
    <section class="panel" id="accounts" data-act="Hesaplar" data-min="ref">
      <h2>Hesaplar</h2>
      <p>Giriş sırasına göre. Şifreyi elle yazmak yerine ${ui('Kopyala')} düğmesini kullanın. Bu hesaplar yalnızca bu test içindir; başkalarıyla paylaşmayın.</p>
      ${loginTable(chain)}
      ${others.length ? `<details class="more"><summary>Zincirde gerekmeyen diğer hesaplar (isteğe bağlı keşif için)</summary>${loginTable(others)}</details>` : ''}
    </section>`;

    const pairs = `
    <section class="panel" id="pairs" data-act="Dört göz" data-min="ref">
      <h2>Dört göz: Kim girer, kim onaylar?</h2>
      <p>Bir kaydı giren kişi onu onaylayamaz. Bu yüzden onay adımlarında çıkış yapıp diğer hesapla girersiniz.</p>
      <ul class="pairs">
        <li><b>${esc(c.sao.user)}</b> KKN 0'ı girer ${arrow} <b>${esc(c.qa.user)}</b> onaylar.</li>
        <li><b>${esc(c.analyst.user)}</b> laboratuvar sonuçlarını girer ${arrow} <b>${esc(c.labManager.user)}</b> onaylar.</li>
        <li><b>${esc(c.staff.user)}</b> partinin kontrol formunu girer ve kesinleştirme ister ${arrow} <b>${esc(c.qa.user)}</b> formu onaylar ve partiyi kesinleştirir.</li>
        <li><b>${esc(c.shop.user)}</b> depolamayı (KKN 10) girer ${arrow} <b>${esc(c.shopQa.user)}</b> onaylar.</li>
      </ul>
      <p class="order-p" style="margin-top:10px">Arıcının SMS kodu da bir onaydır: Görevlinin girdiğini arıcı kendi telefonundaki kodla doğrular.</p>
    </section>`;

    const look = `
    <section class="act" id="a0" data-act="0 · Örnek Bal Hikâyesi" data-min="5">
      <div class="act-head"><div class="hex">0</div><div class="act-title"><h2>Önce bakın: bitmiş bir bal</h2><p>Zincirin sonunda ne çıktığını görmek için önce hazır bir partinin Bal Hikâyesi'ni açın. Giriş gerekmez.</p><div class="tags"><span class="tag min">≈ 5 dk</span></div></div></div>
      <ol class="steps">${step('0.1', 'Bal Hikâyesi\'ni okuyun', '<div class="who">Giriş yok · telefon ya da bilgisayar</div>', [
        ['click', `${link(d.story, 'Örnek Bal Hikâyesi' + (d.historyBatch ? ` (${d.historyBatch})` : ''))}`],
        ['see', `<ul><li>Üstte kırmızı TEST şeridi: Bu bir test partisi.</li><li>Rozetler, laboratuvar raporu ve doğrulama kodu, balın yolculuğu (arılık, teslim, laboratuvar, paketleme, raf), kontrol noktaları.</li><li>En altta ${ui('Bu balı aldınız mı?')} kutusu: ${ui('Ballarıma kaydet')} ve ${ui('Üreticiye geri bildirim gönder')}.</li></ul>`],
        ['why', 'Sizin partiniz de 4.7\'de böyle bir sayfa alacak. Arılığın kesin yeri hiç yayımlanmaz, yalnızca il ve ilçe görünür.']
    ])}
      </ol>
    </section>`;

    const a1 = act(1, 'a1', 'Arıcı kaydı', 'Arıcı kaydı', `${esc(orgTr(c.reg.org))} yeni arıcıyı sisteme alır.`, 10, [
        step('1.1', 'Yeni arıcıyı kaydedin', who(c.reg), [
            ['click', `Menü ${ui('Arıcı kaydı')}${arrow}${ui('İşletme tanımlama numarası (AKS) veya platform numarası')} = ${val(b.registry)}${arrow}${ui('Bul veya kaydet')}.`],
            ['type', `<ul>
              <li>${ui('Ad')} ${val(b.first)} · ${ui('Soyad')} ${val(b.last)} · ${ui('Doğum Tarihi')} ${code(b.birthTr)}</li>
              <li>${ui('Cep telefonu')} ${val(b.phone)} · ${ui('SMS dili')} Türkçe</li>
              <li>${ui('Arıcılar birliği (isteğe bağlı)')} ${esc(p.assoc)}</li>
              <li>Arılık: ${ui('İl')} ${esc(b.province)}, ${ui('İlçe')} ${esc(b.district)}, ${ui('Mevki (köy, yayla, tarla)')} ${val(b.locality)}, ${ui('Kovan Sayısı')} ${val(b.hives)}, ${ui('Konum Enlemi')} ${val(b.lat)}, ${ui('Konum Boylamı')} ${val(b.lng)}</li>
              <li>${ui('Eğitim Seviyesi')}, ${ui('Ana üretim amacı')}, ${ui('Arıcılık Türü')}, ${ui('Arıcının ürettiği bal türleri')}: İsteğe bağlı, boş bırakabilirsiniz.</li>
              <li>İşaretleyin: <i>"Arıcı, adının herkese açık sayfalarda gösterilmesini kabul ediyor (isteğe bağlı)"</i>, <i>"Arıcı, teslimatlar ve analiz sonuçları hakkında SMS bildirimlerini kabul ediyor (isteğe bağlı)"</i>, ${ui('Beyanınız')} altındaki kutu ve ${ui('Arıcıya giriş bilgilerini de SMS ile gönder')}.</li>
            </ul>`],
            ['click', `${ui('Kod gönder')}${arrow}${msg('Arıcının telefonuna bir kod gönderildi. Arıcının okuduğu kodu girin.')}`],
            ['sms', `Yeni sekmede test gelen kutusu: ${inboxLink}. ${esc(b.phone)} · ${esc(b.name)} satırında <i>Kayıt ve rıza</i> mesajındaki 6 haneli kodu ${ui('SMS\'teki kod (6 hane)')} alanına yazın${arrow}${ui('Kaydı onayla')}.`],
            ['see', `${msg('Arıcı kaydedildi ve doğrulandı; giriş bilgileri SMS ile gönderildi.')} Başlıkta arıcının platform numarası (TR-BEE-TEST-…) görünür. Gelen kutusuna ikinci bir mesaj düşer: <i>Giriş bilgileri</i> (kullanıcı adı ve geçici şifre; 7.1'de isteğe bağlı).`],
            ['next', 'Kimsenin İşlerim listesine bir şey düşmez; kayıt tamam. Teslimata geçin.'],
            ['warn', `${ui('Yeni giriş bilgilerini gönder')}'e basmayın: İlk mesajdaki geçici şifreyi geçersiz kılar. Kod 5 dakika geçerlidir; gelmezse 60 saniye bekleyip ${ui('Yeni kod gönder')}.`]
        ])
    ]);

    const c1 = p.c1, c2 = p.c2;
    const a2 = act(2, 'a2', 'Teslim ve KKN 0', 'Birliğe teslim ve ön denetim', 'En uzun form burada; acele etmeyin.', 20, [
        step('2.1', 'Teslimatı kaydedin', who(c.sao), [
            ['click', `Menü ${ui('Teslim almalar')}${arrow}${ui('Teslim al')}${arrow}${ui('Arıcının işletme tanımlama numarası veya platform numarası')} = ${val(b.registry)}${arrow}${ui('Bul')}.`],
            ['type', `<ul>
              <li>${ui('Arılık')}: ${esc(b.province)} – ${esc(b.district)} – ${esc(b.locality)} (tek arılık, seçili gelir)</li>
              <li>${ui('Bal türü')} Kestane Balı · ${ui('Üretim dönemi')} TEST ile başlayan 2026 kestane sezonu · ${ui('Teslim tarihi')} bugün</li>
              <li>Menşe ${ui('İl')} / ${ui('İlçe')} ${esc(b.province)} / ${esc(b.district)} · ${ui('Laboratuvar')} ${esc(p.lab)}</li>
              <li>${ui('Şahit numunelerin saklandığı yer')} Yönetim ofisi, şahit numune dolabı · ${ui('Saklama bitişi')} dolu gelir (boşsa iki yıl sonrası)</li>
              <li>${ui('Numune kavanozlarının kapağı')}: ${ui('Güvenlik düğmeli kapak')} (seçili gelir)</li>
              <li><b>Kap 1:</b> ${ui('Nasıl kapatılıyor?')} ${ui('Arıcının kabı + mühür etiketi')} · ${ui('Tür')} Teneke · ${ui('Net kg')} ${code(c1.net)} · ${ui('Brüt kg')} ${code(c1.gross)} · ${ui('Gelişte')} ${ui('Mühürsüz geldi (olağan)')} · ${ui('Numune kavanozunun mühür etiketi')} ${val(c1.jar)} · ${ui('Şahit numune kavanozunun mühür etiketi')} ${val(c1.counter)} · ${ui('Düğme aşağıda')} işaretleyin · ${ui('Mühür etiketinin kodu')} ${val(c1.closing)}</li>
              <li><b>Kap 2:</b> ${ui('Kap ekle')}${arrow}${ui('Birliğin kalıcı kabı')} · ${ui('Birliğin kabının kodu')} ${val(s.box)} (altında "Kayıtlı: Varil …" çıkar) · ${ui('Net kg')} ${code(c2.net)} · ${ui('Brüt kg')} ${code(c2.gross)} (kabın boş ağırlığı 18 kg) · ${ui('Mühürsüz geldi (olağan)')} · ${ui('Numune kavanozunun mühür etiketi')} ${val(c2.jar)} · ${ui('Şahit numune kavanozunun mühür etiketi')} ${val(c2.counter)} · ${ui('Düğme aşağıda')} · ${ui('Mühür kodu (etiket veya plastik mühür)')} ${val(c2.closing)}</li>
              <li>Her kodun altında ${msg('Havuzda ve kullanılmamış')} çıkmalı. Alttaki ${ui('Arıcının onayladıkları')} kartında iki kabın bütün kodları listelenir.</li>
            </ul>`],
            ['click', `${ui('Kod gönder')}.`],
            ['sms', `Gelen kutusunda (${inboxLink}) <i>Teslimat onayı</i> mesajı: Kap sayısı, kilo ve numune sayısı doğru mu? Kodu ${ui('SMS\'teki kod (6 hane)')} alanına yazın${arrow}${ui('Teslimatı onayla')}.`],
            ['see', `${msg('Teslimat arıcı tarafından onaylandı ve #… numaralı lot olarak kaydedildi.')} Lot numarasını not alın ve buraya yazın: <span class="lotbox" style="display:inline-flex;padding:2px 8px"><input class="lot-input" id="lot-21" inputmode="numeric" aria-label="Lot numaranız"></span> Rehberdeki <span class="lot">#…</span> yerlerine geçer.`],
            ['next', `${esc(c.sao.user)}: ${ui('İşlerim')}${arrow}${ui('Girilecek değerler')} "KKN 0 · ${LOT}". ${esc(c.analyst.user)}: ${ui('Teslim alınacak numuneler')} (iki kavanoz).`],
            ['warn', `Ondalıkta virgül de nokta da olur. Brüt kg, net kg'dan küçük olamaz. Bir kod kırmızı olursa yazımı kontrol edin; kod kullanılmışsa yedek kodlardan devam edin: etiket ${p.spareLabels.map(code).join(' ')} · plastik mühür ${p.sparePlastics.map(code).join(' ')}. ${ui('Hasatta saha denetçisi mühürledi')}'yi seçmeyin.`]
        ]),
        step('2.2', 'KKN 0: ön denetimi girin', who(c.sao, 'aynı oturum'), [
            ['click', `${ui('İşlerim')}${arrow}${ui('Girilecek değerler')}${arrow}"KKN 0 · ${LOT}".`],
            ['type', `21 soru. Evet/Hayır sorularının hepsine ${code('Evet')}. Üç metin sorusu: Çevresel faktörlerin izlenmesi ${val(tr(d.ccp0.text))}, temizlik yöntemleri (Evet ise…) ${val(tr(d.ccp0['If yes']))}, suyun uygunluğu (ne ölçüde…) ${val(tr(d.ccp0['To what extent']))}. Sonra ${ui('İzleme Kayıtlarını Kaydet')}.`],
            ['see', `${msg('KKN 0 değerleri kaydedildi.')}`],
            ['next', `${esc(c.qa.user)}: ${ui('Onaylanacak değerler')} "KKN 0 · ${LOT}".`]
        ]),
        step('2.3', 'KKN 0\'ı onaylayın', who(c.qa), [
            ['click', `Çıkış yapıp ${esc(c.qa.user)} ile girin${arrow}${ui('İşlerim')}${arrow}${ui('Onaylanacak değerler')}${arrow}"KKN 0 · ${LOT}"${arrow}sayfanın altında ${ui('Onayla')}.`],
            ['see', msg('KKN kaydı onaylandı.')],
            ['why', `Üstteki "${esc('Salt okunur')}" notu, onaylayanın değerleri değiştiremeyeceğini söyler. Kaydı giren onaylayamaz; iki rol taşıyan biri bile kendi kaydını onaylayamaz.`]
        ])
    ]);

    const valsBox = (title, pairsList) => `<div class="vbox"><h3>${title}</h3><dl>${pairsList.map(([k, v]) => `<dt>${esc(k)}</dt><dd>${esc(v)}</dd>`).join('')}</dl></div>`;
    const ccp1 = CCP1.map(([k, t]) => [t, tr(d.suggested('CCP 1|' + k))]);
    const sheet = SHEET.map(([title, list]) => [title, list.map(([k, t]) => [t, tr(d.suggested(k))])]);

    const a3 = act(3, 'a3', 'Laboratuvar', 'Laboratuvar: kabul, karışım numunesi, sonuç, onay', 'Laboratuvar kavanozların mührünü kontrol eder, karışım numunesini analiz eder; laboratuvar müdürü raporu onaylar.', 15, [
        step('3.1', 'Kavanozları kabul edin, karışım numunesini yapın', who(c.analyst), [
            ['click', `Menü ${ui('Numuneler ve laboratuvar')}${arrow}${ui('Laboratuvarınıza gelen numuneler')}: Yalnızca kendi lotunuzun (${LOT}) iki kavanozu: S-<span class="lotn">…</span>-C1 ve S-<span class="lotn">…</span>-C2. Her kavanozda ${ui('Mühür numarası kayıtla aynı')}, ${ui('Etiket sağlam')}, ${ui('Düğme aşağıda')} = Evet${arrow}${ui('Kabulü kaydet')}. Sonra ${ui('Karışım numunesine hazır lotlar')}${arrow}${ui('Karışım numunesini oluştur')} · ${LOT}.`],
            ['see', `Her kavanozda ${msg('Kavanoz teslim alındı; mühür numarası, etiket ve kapak yerinde.')}, sonra ${msg('… karışım numunesi 2 kavanozdan oluşturuldu; sonuçlarını girin.')} ve rapor formu açılır.`]
        ]),
        step('3.2', 'Sonuçları girin ve onaya gönderin', who(c.analyst, 'açılan rapor formunda'), [
            ['type', `${ui('Rapor numarası')} ${val(p.report)} · ${ui('Düzenleme tarihi')} bugün · 17 sonuç (aşağıdaki "Yazacağınız değerler", KKN 1) · ${ui('Rapor PDF')}${arrow}${ui('PDF seç')}: TOP4-ornek-laboratuvar-raporu.pdf.`],
            ['click', `${ui('Kaydet')} (${msg('Laboratuvar sonuçları kaydedildi.')})${arrow}${ui('Onaya gönder')}.`],
            ['see', msg('Rapor onaya gönderildi; bir Laboratuvar müdürü (başka bir kişi) onaylamalı.')],
            ['next', `${esc(c.labManager.user)}: ${ui('Onaylanacak laboratuvar raporları')} "${esc(p.report)}".`],
            ['warn', `Elektriksel İletkenlik'e ${code(tr(d.suggested('CCP 1|Electrical Conductivity')))} yazın: Kestane balında en az 0,8 mS/cm beklenir. KKN 0 onaylanmadan (2.3) sonuçlar kaydedilmez.`]
        ]),
        step('3.3', 'Laboratuvar müdürü onaylar', who(c.labManager), [
            ['click', `${ui('İşlerim')}${arrow}${ui('Onaylanacak laboratuvar raporları')}${arrow}${esc(p.report)}${arrow}${ui('Onayla')}.`],
            ['see', `${msg('Laboratuvar raporu onaylandı; sonuçlar artık lotun KKN 1 değerleri.')} Sayfada herkese açık doğrulama bağlantısı görünür.`],
            ['next', `${esc(c.qa.user)}: ${ui('Paketlemeye hazır mı?')} "${LOT}".`]
        ])
    ]);

    const a4 = act(4, 'a4', 'Parti ve kesinleştirme', 'Paketlemeye hazır, parti ve kesinleştirme', `Birlikte iki kişi sırayla çalışır: ${esc(c.staff.user)} girer, ${esc(c.qa.user)} onaylar.`, 25, [
        step('4.1', 'Bal paketlemeye hazır', who(c.qa), [
            ['click', `${ui('İşlerim')}${arrow}${ui('Paketlemeye hazır mı?')}${arrow}"${LOT}"${arrow}${ui('Bal paketlemeye hazır')}.`],
            ['see', `${msg('Bal paketlemeye hazır: KKN 2–6 bu lota uygulanmaz.')} Kartta yeşil ${ui('Paketlemeye hazır')}.`],
            ['why', 'Birlik balı ısıtmadan, süzmeden paketler; onaylı laboratuvar raporundan sonra bal doğrudan paketlemeye gider. Düğmeyi yalnızca kalite güvence sorumlusu görür.'],
            ['next', `${esc(c.staff.user)}: ${ui('Partiye hazır lotlar')}.`]
        ]),
        step('4.2', 'Partiyi açın', who(c.staff), [
            ['click', `${ui('Kurumum')}${arrow}${ui('Yeni parti')} (ya da ${ui('İşlerim')}${arrow}${ui('Partiye hazır lotlar')}).`],
            ['type', `${ui('Parti adı')} ${val(p.batch)} · ${ui('Üretim Tarihi')} bugün · Tabloda <b>yalnızca kendi lotunuz</b> (${LOT}, ${esc(b.district)} – ${esc(b.locality)}) ${ui('Kullan')} işaretli kalsın; diğer satırların işaretini kaldırın. ${ui('Bu partiye giren kilogram')} dolu gelir.`],
            ['click', ui('Partiyi oluştur')],
            ['see', `${msg('Parti … kontrol noktasıyla oluşturuldu; kontrol noktaları İşlerim\'de.')} Parti sayfasında ${ui('Kaynak lotların kapları')} kartında iki kap ${ui('Mühürlü')}.`],
            ['warn', 'Tablodaki bütün lotlar işaretli gelir. Başkasının lotunu partinize katmayın.']
        ]),
        step('4.3', 'Kapları partiye boşaltın', who(c.staff, 'aynı sayfa'), [
            ['click', `${ui('Kaynak lotların kapları')}: Her kabın satırında ${ui('Kapanış mührü: Okutun veya yazın')} alanına kabın kapanış mührü${arrow}${ui('Mühür sağlam')} işaretleyin${arrow}${ui('Bu partiye boşalt')}. Kap 1: ${val(c1.closing)} · Kap 2: ${val(c2.closing)}.`],
            ['see', `Kap satırında "${esc('… partisine boşaltıldı')}".`],
            ['why', 'Kap, partiye boşaltılana kadar mühürlü kalır. Beklenen kod sayfada yazmaz: Mührün kendisini okutmak gerekir. Farklı bir kod ya da Mühür kırık seçilirse kap boşaltılmaz ve bu kontrol kaydedilir.']
        ]),
        step('4.4', 'Kontrol formu: KKN 7–10', who(c.staff, 'aynı sayfa'), [
            ['click', `${ui('Kontrol formunu aç')}.`],
            ['type', `12 değer (aşağıdaki "Yazacağınız değerler", KKN 7–10)${arrow}${ui('Formu kaydet')}.`],
            ['see', msg('Kontrol formu kaydedildi.')],
            ['next', `${esc(c.qa.user)}: ${ui('Onaylanacak değerler')} (partinizin formu).`]
        ]),
        step('4.5', 'Formu onaylayın', who(c.qa), [
            ['click', `${ui('İşlerim')}${arrow}${ui('Onaylanacak değerler')}${arrow}partinizin kontrol formu${arrow}${ui('Listelenenlerin hepsini onayla')}.`],
            ['see', `${msg('Onaylandı: KKN 7, KKN 8, KKN 9, KKN 10.')} Bir değer hatalıysa tek KKN sayfasında ${ui('Geri gönder')} ile gerekçe yazıp girene geri gönderebilirsiniz.`]
        ]),
        step('4.6', 'Kesinleştirme isteyin', who(c.staff), [
            ['click', `${ui('Kurumum')}${arrow}${ui('Partiler')}${arrow}"${esc(p.batch)}" satırında ${ui('Aç')}${arrow}${ui('Kesinleştirme talep et')}.`],
            ['see', msg('Kesinleştirme talep edildi; bir Kalite Güvence Sorumlusu (başka bir kişi) onaylamalı.')],
            ['next', `${esc(c.qa.user)}: ${ui('Kesinleştirme talepleri')} "${esc(p.batch)}".`]
        ]),
        step('4.7', 'Partiyi kesinleştirin: Bal Hikâyesi yayında', who(c.qa), [
            ['click', `${ui('İşlerim')}${arrow}${ui('Kesinleştirme talepleri')}${arrow}"${esc(p.batch)}"${arrow}${ui('Onayla ve kesinleştir')}.`],
            ['see', `${msg('Parti kesinleşti.')} ${ui('Mühürlendi')}, yanında ${ui('Bal Hikâyesini aç')} ve ${ui('QR\'ı indir')}.`],
            ['next', `${ui('Bal Hikâyesini aç')} bağlantısını kopyalayıp saklayın: 6. bölümde lazım.`],
            ['why', 'Bir kişi ister, başka biri onaylar. Kesinleştiği anda parti ve lotları kilitlenir; QR\'ın arkasındaki Bal Hikâyesi herkese açılır.']
        ])
    ]);

    const a5 = act(5, 'a5', 'Sevk ve market', 'Markete sevk, teslim alma, depolama', `Bal ${esc(p.market)}'e gider; market depolama koşullarını girer, kendi kalite sorumlusu onaylar.`, 10, [
        step('5.1', 'Birlik gönderir', who(c.staff), [
            ['click', `Menü ${ui('Sevkiyatlar ve stok')}${arrow}${ui('Elinizdeki partiler')}${arrow}"${esc(p.batch)}" satırında ${ui('Sevk et')}${arrow}${ui('Alıcı')} ${esc(p.market)}, ${ui('Miktar (kg)')} ${val(p.ship)}${arrow}${ui('Sevk et')}.`],
            ['see', msg('Sevkiyat oluşturuldu; muhafaza, alıcı onaylayınca ona geçer.')],
            ['next', `${esc(c.shop.user)}: ${ui('Onaylanacak sevkiyatlar')} "${esc(p.batch)} · ${p.ship} kg".`]
        ]),
        step('5.2', 'Market teslim alır', who(c.shop), [
            ['click', `${ui('Sevkiyatlar ve stok')}${arrow}${ui('Gelen sevkiyatlar')}${arrow}"${esc(p.batch)}" satırında ${ui('Teslimi onayla')}.`],
            ['see', msg('Teslim onaylandı; bu miktar artık sizde.')]
        ]),
        step('5.3', 'Depolama koşulları (KKN 10)', who(c.shop, 'aynı oturum'), [
            ['click', `${ui('Sevkiyatlar ve stok')}${arrow}${ui('Elinizdeki partiler')}${arrow}"${esc(p.batch)}" satırında ${ui('Depolama')} sütunundaki ${ui('KKN 10')}.`],
            ['type', `Sıcaklık ${code(tr(d.suggested('CCP 10|Temperature')))}, Bağıl Nem ${code(tr(d.suggested('CCP 10|Relative Humidity')))}, Kavanozlar karanlıkta muhafaza ediliyor mu? ${code(tr(d.suggested('CCP 10|Are the jars kept in the dark?')))}${arrow}${ui('Kaydet')}.`],
            ['see', msg('Depolama değerleri kaydedildi.')],
            ['next', `${esc(c.shopQa.user)}: ${ui('Onaylanacak değerler')} "KKN 10 · ${esc(p.batch)}".`]
        ]),
        step('5.4', 'Marketin kalite sorumlusu onaylar', who(c.shopQa), [
            ['click', `${ui('İşlerim')}${arrow}${ui('Onaylanacak değerler')}${arrow}"KKN 10 · ${esc(p.batch)}"${arrow}${ui('Onayla')}.`],
            ['see', `${msg('KKN kaydı onaylandı.')} Dört göz markette de geçerli.`]
        ])
    ]);

    const a6 = act(6, 'a6', 'Tüketici', 'Bal Hikâyesi ve tüketici', 'Hesapsız herkes Bal Hikâyesi\'ni görür; tüketici hesabı balı kaydetmeyi ve birliğe yazmayı ekler.', 15, [
        step('6.1', 'Partinizin Bal Hikâyesi\'ni okuyun', '<div class="who">Giriş gerekmez · 4.7\'de kopyaladığınız bağlantı</div>', [
            ['click', 'Bağlantıyı açın (ya da QR\'ı indirip telefonla okutun).'],
            ['see', `Arıcınız ${esc(b.name)}, il ve ilçe (${esc(b.province)} / ${esc(b.district)}), laboratuvar raporu ${esc(p.report)} yerine doğrulama kodu, KKN 0 ve KKN 7–10, rafta ${esc(p.market)}.`]
        ]),
        step('6.2', 'Tüketici olarak girip balı kaydedin', who(c.consumer), [
            ['click', `Bal Hikâyesi'nin en altında ${ui('Bu balı aldınız mı?')}${arrow}${ui('Giriş Yap')}${arrow}tüketici hesabınızla girin; aynı hikâyeye dönersiniz${arrow}${ui('Ballarıma kaydet')}${arrow}onay sayfasında yine ${ui('Ballarıma kaydet')}.`],
            ['see', `${msg('Bal, Ballarım listesine kaydedildi.')} ${ui('Ballarım')} listesinde örnek bal da kayıtlıdır; yenisi ${esc(p.batch)}.`],
            ['why', 'Tüketici hesabı bu testte hazır; yeni hesap açmanız gerekmez. Birlik tüketicinin adını görmez, yalnızca takma kodunu (C-…) görür.']
        ]),
        step('6.3', 'Üreticiye yazın', who(c.consumer, 'aynı oturum'), [
            ['click', `Hikâyeye dönün${arrow}${ui('Üreticiye geri bildirim gönder')}${arrow}${ui('Konu nedir?')} (ör. Tat veya koku)${arrow}${ui('Mesajınız (en fazla 1000 karakter)')}, ör. ${val('Koyu ve hafif buruk. Buzdolabında mı saklamalıyım?')}${arrow}${ui('Geri bildirim gönder')}.`],
            ['see', msg('Geri bildiriminiz üreticiye gönderildi.')],
            ['next', `${esc(c.qa.user)}: ${ui('Tüketici geri bildirimi')} "C-… · ${esc(p.batch)}".`],
            ['warn', 'Mesaja kişisel veri (ad, telefon, adres) yazmayın. Her tüketici bir partiye bir kez yazabilir.']
        ]),
        step('6.4', 'Birlik yanıtlar', who(c.qa), [
            ['click', `Menü ${ui('Tüketici geri bildirimleri')} (ya da ${ui('İşlerim')}${arrow}${ui('Tüketici geri bildirimi')})${arrow}mesaj${arrow}sayfanın altında ${ui('Tüketiciye yanıtınız')}${arrow}${ui('Yanıtı gönder')}.`],
            ['see', msg('Yanıt tüketiciye gönderildi.')]
        ]),
        step('6.5', 'Tüketici yanıtı okur', who(c.consumer), [
            ['click', ui('Ballarım')],
            ['see', `${ui('Geri bildirimlerim')} altında ${ui('Üreticinin yanıtı')}. Aynı sayfada ${ui('Laboratuvar raporu doğrula')} (${ui('Sorgula')}).`]
        ])
    ]);

    const a7 = act(7, 'a7', 'Arıcının portalı (isteğe bağlı)', 'Arıcının gözünden (isteğe bağlı)', 'Kaydettiğiniz arıcı kendi teslimatını ve balının partisini görür.', 5, [
        step('7.1', 'Arıcı ilk kez giriş yapar', `<div class="who">Giriş: <b>TR-BEE-TEST-…</b> <em>1.1'deki "Giriş bilgileri" mesajındaki kullanıcı adı ve geçici şifre · gizli pencerede</em></div>`, [
            ['click', `Gizli pencerede ${signIn}${arrow}kullanıcı adı ve geçici şifre${arrow}${ui('Şifrenizi belirleyin')}: ${ui('Yeni Şifre')} ve ${ui('Şifreyi onaylayın')} (en az 10 karakter, kendiniz seçin)${arrow}${ui('Şifreyi Güncelle')}.`],
            ['see', `${msg('Yeni şifreniz belirlendi.')} Arıcının kendi alanı: ${ui('Teslimatlarım')} ve balının girdiği parti.`],
            ['warn', 'Bu yeni hesap test SMS gelen kutusunu açamaz (test seti hesabı sayılmaz); kutuyu diğer hesaplarla açın. Geçici şifre 72 saat geçerlidir.']
        ])
    ]);

    const valuesPanel = `
    <section class="panel" id="values" data-act="Yazacağınız değerler" data-min="ref">
      <h2>Yazacağınız değerler</h2>
      <p>Hepsi platformun limitleri içinde. Ondalıkta virgül de nokta da olur.</p>
      <div class="vals">
        ${valsBox('Teslimat', [['Kap 1 (teneke)', `${c1.net} / ${c1.gross} kg`], ['Kap 1 kavanozlar', `${c1.jar} · ${c1.counter}`], ['Kap 1 kapanış', c1.closing],
            ['Kap 2 (birliğin kabı)', `${s.box} · ${c2.net} / ${c2.gross} kg`], ['Kap 2 kavanozlar', `${c2.jar} · ${c2.counter}`], ['Kap 2 kapanış', c2.closing]])}
        ${valsBox('KKN 0 (21 soru)', [['Evet/Hayır soruları', 'Evet'], ['Çevresel faktörler', tr(d.ccp0.text)], ['Temizlik yöntemi', tr(d.ccp0['If yes'])], ['Su testleri', tr(d.ccp0['To what extent'])]])}
        ${valsBox('KKN 1 · laboratuvar (17)', ccp1)}
        ${sheet.map(([t, l]) => valsBox(t + (t === 'KKN 10' ? ' (birlik formu ve market)' : ''), l)).join('\n        ')}
        ${valsBox('Diğer', [['Rapor numarası', p.report], ['Parti adı', p.batch], ['Sevk', p.ship + ' kg'], ['Yedek etiketler', `${p.spareLabels[0]} – ${p.spareLabels.at(-1)}`], ['Yedek plastik mühürler', `${p.sparePlastics[0]} – ${p.sparePlastics.at(-1)}`]])}
      </div>
    </section>`;

    const trouble = `
    <section class="panel" id="trouble" data-act="Sorun giderme" data-min="ref">
      <h2>Sorun giderme</h2>
      <div class="qa">
        <details><summary>Kod gelmedi ya da süresi doldu</summary><p>Gelen kutusu 15 saniyede bir yenilenir; sayfayı elle de yenileyebilirsiniz. Kod 5 dakika geçerlidir. 60 saniye bekleyip ${ui('Yeni kod gönder')}; yeni kod eskisini iptal eder.</p></details>
        <details><summary>Giriş olmuyor</summary><p>Şifreyi ${ui('Kopyala')} ile alın. Sayfa ${msg('Bu tarayıcıda … olarak giriş yapılmış durumda.')} diyorsa ${ui('Çıkış yap ve başka biri olarak gir')}.</p></details>
        <details><summary>Bir mühür kodu kırmızı oluyor</summary><p>Yazımı kontrol edin (TEST- ile başlar). Kod kullanılmışsa yedek kodlarınızdan birini kullanın; başka bir setin kodunu kullanmayın.</p></details>
        <details><summary>Laboratuvar sonuçları kaydedilmiyor</summary><p>KKN 0 önce onaylanmalı (2.3). Değerleri tablodan yazın; Elektriksel İletkenlik kestane balında en az 0,8. PDF olarak TOP4-ornek-laboratuvar-raporu.pdf'i seçin.</p></details>
        <details><summary>İşlerim'de kaydımı bulamıyorum</summary><p>Doğru hesapla mı girdiniz? Başka test edenlerin işleri de listede görünür: Kendi lot numaranıza (${LOT}) ve parti adınıza bakın.</p></details>
        <details><summary>Yanlış bir değer onaylandı</summary><p>Onaylanmış kayıtlar ancak iki yöneticinin düzeltmesiyle değişir. Testi düzenleyenlere yazın; bunu onlar yapar.</p></details>
      </div>
    </section>
    <footer class="contact">${esc(CONTACT)}</footer>`;

    return {
        title: `TOP4 Test Rehberi · Set ${s.n}${h.mask ? ' (önizleme)' : ''}`,
        subtitle: `Saha testi · Set ${s.n} · ${esc(b.name)}`,
        drawer,
        body: [hero, start, accountsPanel, pairs, look, a1, a2, a3, a4, a5, a6, a7, valuesPanel, trouble].join('\n')
    };
}

// ================================================================ B. role cards (one set, field session)
export function renderCards(d, h) {
    const s = d.set, b = s.bee, c = cast(d), p = plan(d);
    const { ui, code, msg, arrow, esc, link } = h;
    const c1 = p.c1, c2 = p.c2;
    const addr = d.base.replace(/^https:\/\//, '');
    const account = (user, extra = []) => `<div class="account"><div><small>Kullanıcı adı</small><b>${esc(user)}</b></div><div><small>Şifre</small><b>${h.pwText(user)}</b></div><div><small>Adres</small><b style="font-size:.95rem">${esc(addr)}</b></div>${extra.join('')}</div>`;
    const flow = (from, to, partner) => `<div class="flow"><div><small>Sizden önce</small>${from}</div><div><small>Sizden sonra</small>${to}</div><div><small>Dört göz ortağınız</small>${partner}</div></div>`;
    const foot = `<div class="foot"><span>TOP4HoneyChains saha testi · Set ${s.n} · TEST verisi</span><span>${esc(CONTACT)}</span></div>`;
    let num = 0;
    const card = (title, person, user, flowHtml, steps, extra = '') => `
<section class="sheet">
  <div class="head"><div class="hex">${++num}</div><div class="t"><div class="eyebrow">Rol kartı · ${esc(p.assoc)} saha oturumu · Set ${s.n}</div><h1>${esc(title)}</h1><p>${person}</p></div></div>
  ${account(user)}
  ${flowHtml}
  <h2>Ne yaparsınız</h2>
  <ol class="do">${steps.map(x => `<li><div>${x}</div></li>`).join('')}</ol>
  ${extra}
  ${foot}
</section>`;
    const signIn = `Giriş: ${ui('Kullanıcı Adı')}, ${ui('Şifre')}${arrow}${ui('Giriş Yap')}. Ekran İngilizceyse sağ üstten Türkçe'yi seçin; ${ui('Kısa bir tur')} çıkarsa ${ui('Turu atla')}.`;
    const person = a => `${esc(a.person)} · ${esc(roleTr(a.role))} · ${esc(orgTr(a.org))}`;
    const LOTC = '<b>#lot</b>';
    const lotNote = `Lot numarası teslimattan sonra duyurulur (${LOTC}); listelerde hep onu seçin.`;
    const ccp1 = CCP1.map(([k, t]) => [t, tr(d.suggested('CCP 1|' + k))]);
    const sheetVals = SHEET.flatMap(([t, l]) => l.map(([k, n]) => [`${t} · ${n}`, tr(d.suggested(k))]));
    const valTable = (rows, cols = 2) => {
        const per = Math.ceil(rows.length / cols);
        return `<div class="cols">${Array.from({ length: cols }, (_, i) => `<table><tbody>${rows.slice(i * per, (i + 1) * per).map(([k, v]) => `<tr><td>${esc(k)}</td><td class="mono">${esc(v)}</td></tr>`).join('')}</tbody></table>`).join('')}</div>`;
    };
    const inboxDigits = b.digits;

    // ---- the organizer page (for the owner)
    const order = [
        ['1', `${c.reg.user} + arıcı`, 'Arıcı kaydı; arıcı SMS kodunu okur', '–'],
        ['2', `${c.sao.user} + arıcı`, 'Teslimat: 2 kap, 4 kavanoz, mühürler; arıcı SMS kodunu okur. Lot numarasını tahtaya yazın.', '1'],
        ['3', c.sao.user, 'KKN 0 (21 soru)', '2'],
        ['4', c.analyst.user, 'Kavanoz kabulü ve karışım numunesi (kavanozlar elden gelir)', '2'],
        ['5', c.qa.user, 'KKN 0 onayı', '3'],
        ['6', c.analyst.user, 'Sonuçlar, PDF, onaya gönder', '4 ve 5'],
        ['7', c.labManager.user, 'Rapor onayı', '6'],
        ['8', c.qa.user, 'Bal paketlemeye hazır', '7'],
        ['9', c.staff.user, 'Yeni parti, kapları boşalt, kontrol formu (KKN 7–10)', '8'],
        ['10', c.qa.user, 'Formu onayla', '9'],
        ['11', c.staff.user, 'Kesinleştirme talebi', '10'],
        ['12', c.qa.user, 'Onayla ve kesinleştir; QR\'ı ekranda göster', '11'],
        ['13', c.staff.user, `Markete sevk (${p.ship} kg)`, '12'],
        ['14', c.shop.user, 'Teslimi onayla, depolama (KKN 10)', '13'],
        ['15', c.shopQa.user, 'Depolamayı onayla', '14'],
        ['16', c.consumer.user, 'Bal Hikâyesi, Ballarıma kaydet, geri bildirim', '12 (raf adımı 14–15\'ten sonra görünür)'],
        ['17', c.qa.user, 'Geri bildirime yanıt', '16'],
        ['18', c.consumer.user, 'Yanıtı okur', '17']
    ];
        const organizer = `
<section class="sheet compact">
  <div class="head"><div class="hex">★</div><div class="t"><div class="eyebrow">Düzenleyici sayfası · yalnızca düzenleyen için · Set ${s.n}</div><h1>Saha oturumu: ${esc(p.assoc)}</h1><p>Arıcı ${esc(b.name)} (${esc(b.registry)}, ${esc(b.phone)}), ${esc(b.locality)} · parti "${esc(p.batch)}" · rapor ${esc(p.report)}</p></div></div>
  <h2>Sıra ve kim kimi bekler</h2>
  <div class="scroll"><table><thead><tr><th>#</th><th>Kim</th><th>Ne</th><th>Bekler</th></tr></thead><tbody>${order.map(r => `<tr><td>${r[0]}</td><td class="mono">${esc(r[1])}</td><td>${esc(r[2])}</td><td>${esc(r[3])}</td></tr>`).join('')}</tbody></table></div>
  <div class="cols">
    <div><h2>Hazır olsun</h2><ul class="plain">
      <li>Set ${s.n} için basılı TEST mühür etiketleri ${code(s.labels[0])} – ${code(s.labels.at(-1))}. Basmak için ${esc(c.orgAdmin.user)} (kurum yöneticisi, şifre ${h.pwText(c.orgAdmin.user)}) ile girin: ${ui('Teslim almalar')}${arrow}${ui('Mühür havuzu ve kaplar')}${arrow}${ui('Partiler')} tablosunda notu "test set ${s.n} (D-112)" olan mühür etiketi satırı${arrow}${ui('Etiketler (A4 sayfa)')}. ${esc(c.sao.user)} ile de bu sayfa açılıp basılabilir.</li>
      <li>Birliğin kabı ${code(s.box)}: Aynı sayfada ${ui('Kalıcı kaplar')}${arrow}${ui('Etiketler (A4 sayfa)')} (isteğe bağlı).</li>
      <li>Plastik mühürler ${code(s.plastics[0])} – ${code(s.plastics.at(-1))}: Fiziksel karşılığı yok; kodu bir etikete yazıp kaba bağlayın.</li>
      <li>2 kap (bir teneke, bir varil yerine geçen kap) ve 4 boş kavanoz (2 numune, 2 şahit numune).</li>
      <li>Her role bir telefon ya da dizüstü, internet (Wi-Fi ya da mobil veri), basılı kartlar.</li>
      <li>Analistin cihazında TOP4-ornek-laboratuvar-raporu.pdf (bu kartların PDF'i değil: içinde şifreler var).</li>
      <li>Lot numarasını ve parti adını herkesin göreceği bir tahta.</li>
    </ul></div>
    <div><h2>Kararlar</h2><ul class="plain">
      <li><b>Saha denetçisi (${esc(d.accounts.find(a => a.role === 'Field inspector')?.user ?? 'emre.dogan')}) yok:</b> Kaplar mühürsüz gelir (${ui('Mühürsüz geldi (olağan)')}) ve KKN 0'ı numune kabul sorumlusu girer; saha denetçisine iş düşmez.</li>
      <li><b>Arıcı kodları test gelen kutusunda okur:</b> ${esc(c.portal.user)} (${esc(c.portal.person)}'nın portal hesabı, bir test seti hesabı) ile girip ${ui('Test SMS gelen kutusu')}'nu açar ve kodu görevliye okur. Yeni kaydedilen arıcının kendi hesabı (TR-BEE-TEST-…) kutuyu açamaz: Uygulama onu test seti hesabı saymıyor.</li>
      <li><b>Platform yöneticisi gerekmez.</b> Bir düzeltme gerekirse onu düzenleyenler yapar.</li>
      <li><b>Hesaplar</b> her kartın üstünde; bütün liste test-set-logins dosyasında.</li>
      <li>Örnek Bal Hikâyesi: ${link(d.story, d.story.replace(/^https:\/\//, ''))}</li>
    </ul></div>
  </div>
  ${foot}
</section>`;

    const cards = [
        card('Arıcı kayıt görevlisi', person(c.reg), c.reg.user, flow('Arıcı gelir (kimliği ve işletme numarası yanında).', `${esc(c.sao.user)}: teslimat. Platform numarasını ona söyleyin.`, 'Arıcının SMS kodu: Girdiğinizi arıcı doğrular.'), [
            signIn,
            `Menü ${ui('Arıcı kaydı')}${arrow}${ui('İşletme tanımlama numarası (AKS) veya platform numarası')} = ${code(b.registry)}${arrow}${ui('Bul veya kaydet')}.`,
            `${ui('Ad')} ${code(b.first)}, ${ui('Soyad')} ${code(b.last)}, ${ui('Doğum Tarihi')} ${code(b.birthTr)}, ${ui('Cep telefonu')} ${code(b.phone)}, ${ui('SMS dili')} Türkçe, ${ui('Arıcılar birliği (isteğe bağlı)')} ${esc(p.assoc)}.`,
            `Arılık: ${ui('İl')} ${esc(b.province)}, ${ui('İlçe')} ${esc(b.district)}, ${ui('Mevki (köy, yayla, tarla)')} ${code(b.locality)}, ${ui('Kovan Sayısı')} ${code(b.hives)}, ${ui('Konum Enlemi')} ${code(b.lat)}, ${ui('Konum Boylamı')} ${code(b.lng)}. Diğer alanlar isteğe bağlı.`,
            `Aydınlatma metnini arıcıya okuyun. İki rıza kutusunu arıcının cevabına göre, ${ui('Beyanınız')} kutusunu ve ${ui('Arıcıya giriş bilgilerini de SMS ile gönder')}'i işaretleyin${arrow}${ui('Kod gönder')}.`,
            `Arıcının okuduğu kodu ${ui('SMS\'teki kod (6 hane)')} alanına yazın${arrow}${ui('Kaydı onayla')}. Görürsünüz: ${msg('Arıcı kaydedildi ve doğrulandı; giriş bilgileri SMS ile gönderildi.')}`
        ], `<div class="warn"><b>Dikkat:</b> ${ui('Yeni giriş bilgilerini gönder')}'e basmayın; arıcının ilk SMS'teki geçici şifresi geçersiz olur.</div>`),

        card(`Arıcı (${b.name})`, `Kaydedilecek arıcıyı oynuyorsunuz · ${esc(p.assoc)} üyesi · telefon ${esc(b.phone)}`, c.portal.user, flow('Siz başlarsınız.', `${esc(c.reg.user)} (kayıt), sonra ${esc(c.sao.user)} (teslimat).`, 'Sizin SMS kodunuz, görevlinin girdiğini onaylar.'), [
            `${signIn} Bu hesap ${esc(c.portal.person)}'nın portal hesabıdır; siz onu yalnızca SMS'leri okumak için kullanırsınız.`,
            `Sayfanın üstündeki kırmızı TEST şeridinde ${ui('Test SMS gelen kutusu')}${arrow}${ui('Numara')} = ${code(inboxDigits)}${arrow}${ui('Göster')}. Sayfa 15 saniyede bir yenilenir; en yeni mesaj en üstte.`,
            `Kayıtta görevli ${ui('Kod gönder')}'e basınca <i>Kayıt ve rıza</i> mesajı gelir: Adınızın nasıl görüneceğini okuyun, 6 haneli kodu ${esc(c.reg.user)}'ya yüksek sesle söyleyin.`,
            `Ardından <i>Giriş bilgileri</i> mesajı gelir: Kullanıcı adınız (TR-BEE-TEST-…) ve geçici şifreniz. Not alın (6. adım).`,
            `Teslimatta balınızı (2 kap) ${esc(c.sao.user)}'e verin; numune alınır, kaplar önünüzde mühürlenir. <i>Teslimat onayı</i> mesajında kap sayısını, kiloyu (yaklaşık 45 kg) ve numune sayısını kontrol edin; doğruysa kodu söyleyin.`,
            `İsteğe bağlı, en sonda: Gizli pencerede kendi kullanıcı adınız ve geçici şifrenizle girin${arrow}${ui('Şifrenizi belirleyin')}: ${ui('Yeni Şifre')}, ${ui('Şifreyi onaylayın')}${arrow}${ui('Şifreyi Güncelle')}${arrow}${ui('Teslimatlarım')}.`
        ], `<div class="note"><b>Not:</b> Yeni hesabınız test gelen kutusunu açamaz; kutu için yukarıdaki hesabı kullanın. Kod 5 dakika geçerlidir.</div>`),

        card('Numune kabul sorumlusu', person(c.sao), c.sao.user, flow(`${esc(c.reg.user)} (kayıt) ve arıcı.`, `${esc(c.qa.user)} (KKN 0 onayı), ${esc(c.analyst.user)} (kavanozlar).`, `${esc(c.qa.user)} KKN 0'ınızı onaylar.`), [
            `${signIn} Menü ${ui('Teslim almalar')}${arrow}${ui('Teslim al')}${arrow}numara ${code(b.registry)}${arrow}${ui('Bul')}.`,
            `${ui('Bal türü')} Kestane Balı, ${ui('Üretim dönemi')} TEST ile başlayan 2026 sezonu, ${ui('Laboratuvar')} ${esc(p.lab)}, ${ui('Şahit numunelerin saklandığı yer')} Yönetim ofisi, şahit numune dolabı. ${ui('Güvenlik düğmeli kapak')} seçili kalsın.`,
            `<b>Kap 1:</b> ${ui('Arıcının kabı + mühür etiketi')} · Teneke · ${ui('Net kg')} ${code(c1.net)} · ${ui('Brüt kg')} ${code(c1.gross)} · ${ui('Mühürsüz geldi (olağan)')} · numune kavanozu ${code(c1.jar)} · şahit ${code(c1.counter)} · ${ui('Düğme aşağıda')} · ${ui('Mühür etiketinin kodu')} ${code(c1.closing)}.`,
            `<b>Kap 2:</b> ${ui('Kap ekle')}${arrow}${ui('Birliğin kalıcı kabı')} ${code(s.box)} · ${ui('Net kg')} ${code(c2.net)} · ${ui('Brüt kg')} ${code(c2.gross)} · ${ui('Mühürsüz geldi (olağan)')} · numune ${code(c2.jar)} · şahit ${code(c2.counter)} · ${ui('Düğme aşağıda')} · ${ui('Mühür kodu (etiket veya plastik mühür)')} ${code(c2.closing)}.`,
            `${ui('Kod gönder')}${arrow}arıcının okuduğu kod${arrow}${ui('Teslimatı onayla')}. ${msg('… #… numaralı lot olarak kaydedildi.')} Lot numarasını tahtaya yazın; iki numune kavanozunu ${esc(c.analyst.user)}'a verin.`,
            `${ui('İşlerim')}${arrow}${ui('Girilecek değerler')}${arrow}"KKN 0 · ${LOTC}": Evet/Hayır sorularına Evet; metinler ${code(tr(d.ccp0.text))}, ${code(tr(d.ccp0['If yes']))}, ${code(tr(d.ccp0['To what extent']))}${arrow}${ui('İzleme Kayıtlarını Kaydet')}. ${esc(c.qa.user)}'e haber verin.`
        ], `<div class="note"><b>Yedek kodlar:</b> etiket ${esc(p.spareLabels[0])} – ${esc(p.spareLabels.at(-1))} · plastik mühür ${esc(p.sparePlastics[0])} – ${esc(p.sparePlastics.at(-1))}. Her kodun altında "Havuzda ve kullanılmamış" çıkmalı.</div>`),

        card('Kalite güvence sorumlusu (birlik)', person(c.qa), c.qa.user, flow(`${esc(c.sao.user)}, ${esc(c.labManager.user)}, ${esc(c.staff.user)}, ${esc(c.consumer.user)}.`, `${esc(c.staff.user)} (parti), ${esc(c.consumer.user)} (yanıt).`, `${esc(c.sao.user)} (KKN 0) ve ${esc(c.staff.user)} (form, kesinleştirme): Onlar girer, siz onaylarsınız.`), [
            `${signIn} ${ui('İşlerim')}${arrow}${ui('Onaylanacak değerler')}${arrow}"KKN 0 · ${LOTC}"${arrow}sayfanın altında ${ui('Onayla')}. ${msg('KKN kaydı onaylandı.')}`,
            `Laboratuvar onaylayınca: ${ui('İşlerim')}${arrow}${ui('Paketlemeye hazır mı?')}${arrow}${LOTC}${arrow}${ui('Bal paketlemeye hazır')}. ${esc(c.staff.user)}'a haber verin.`,
            `Form gelince: ${ui('İşlerim')}${arrow}${ui('Onaylanacak değerler')}${arrow}partinin kontrol formu${arrow}${ui('Listelenenlerin hepsini onayla')}. ${msg('Onaylandı: KKN 7, KKN 8, KKN 9, KKN 10.')}`,
            `Talep gelince: ${ui('İşlerim')}${arrow}${ui('Kesinleştirme talepleri')}${arrow}"${esc(p.batch)}"${arrow}${ui('Onayla ve kesinleştir')}. ${msg('Parti kesinleşti.')} QR'ı ekranda gösterin ya da ${ui('Bal Hikâyesini aç')} bağlantısını ${esc(c.consumer.user)}'e verin.`,
            `Geri bildirim gelince: Menü ${ui('Tüketici geri bildirimleri')}${arrow}mesaj${arrow}${ui('Tüketiciye yanıtınız')}${arrow}${ui('Yanıtı gönder')}.`
        ], `<div class="note"><b>Not:</b> Onay sayfalarında "Salt okunur" yazar: Değerleri değiştiremezsiniz, yalnızca onaylarsınız ya da ${ui('Geri gönder')} ile gerekçe yazıp geri gönderirsiniz.</div>`),

        card('Personel (birlik)', person(c.staff), c.staff.user, flow(`${esc(c.qa.user)}: "Bal paketlemeye hazır".`, `${esc(c.qa.user)} (onay, kesinleştirme), ${esc(c.shop.user)} (sevkiyat).`, `${esc(c.qa.user)} formunuzu onaylar ve partiyi kesinleştirir.`), [
            `${signIn} ${ui('Kurumum')}${arrow}${ui('Yeni parti')}${arrow}${ui('Parti adı')} ${code(p.batch)}; tabloda yalnızca ${LOTC} ${ui('Kullan')} işaretli kalsın${arrow}${ui('Partiyi oluştur')}.`,
            `${ui('Kaynak lotların kapları')}: Kap 1 ${code(c1.closing)}, Kap 2 ${code(c2.closing)} — her satırda ${ui('Kapanış mührü: Okutun veya yazın')}${arrow}${ui('Mühür sağlam')}${arrow}${ui('Bu partiye boşalt')}.`,
            `${ui('Kontrol formunu aç')}${arrow}aşağıdaki 12 değer${arrow}${ui('Formu kaydet')}. ${esc(c.qa.user)}'e haber verin.`,
            `Onaydan sonra: ${ui('Kurumum')}${arrow}partinin satırında ${ui('Aç')}${arrow}${ui('Kesinleştirme talep et')}.`,
            `Kesinleşince: Menü ${ui('Sevkiyatlar ve stok')}${arrow}${ui('Elinizdeki partiler')}${arrow}${ui('Sevk et')}${arrow}${ui('Alıcı')} ${esc(p.market)}, ${ui('Miktar (kg)')} ${code(p.ship)}${arrow}${ui('Sevk et')}.`
        ], valTable(sheetVals, 2)),

        card('Laboratuvar analisti', person(c.analyst), c.analyst.user, flow(`${esc(c.sao.user)}: iki numune kavanozu.`, `${esc(c.labManager.user)}: rapor onayı.`, `${esc(c.labManager.user)} raporunuzu onaylar.`), [
            `${signIn} Menü ${ui('Numuneler ve laboratuvar')}${arrow}${ui('Laboratuvarınıza gelen numuneler')}: ${LOTC} lotunun iki kavanozunda ${ui('Mühür numarası kayıtla aynı')}, ${ui('Etiket sağlam')}, ${ui('Düğme aşağıda')} = Evet${arrow}${ui('Kabulü kaydet')}.`,
            `${ui('Karışım numunesine hazır lotlar')}${arrow}${ui('Karışım numunesini oluştur')} · ${LOTC}. Rapor formu açılır.`,
            `${ui('Rapor numarası')} ${code(p.report)}, ${ui('Düzenleme tarihi')} bugün, aşağıdaki 17 değer, ${ui('Rapor PDF')}${arrow}${ui('PDF seç')}: TOP4-ornek-laboratuvar-raporu.pdf${arrow}${ui('Kaydet')}.`,
            `${ui('Onaya gönder')}. ${msg('Rapor onaya gönderildi; bir Laboratuvar müdürü (başka bir kişi) onaylamalı.')} ${esc(c.labManager.user)}'a haber verin.`
        ], `${valTable(ccp1, 2)}<div class="warn"><b>Dikkat:</b> KKN 0 onaylanmadan sonuçlar kaydedilmez; ${esc(c.qa.user)}'ün onayını bekleyin.</div>`),

        card('Laboratuvar müdürü', person(c.labManager), c.labManager.user, flow(`${esc(c.analyst.user)}: rapor onaya gönderildi.`, `${esc(c.qa.user)}: "Bal paketlemeye hazır".`, `${esc(c.analyst.user)}: O girer, siz onaylarsınız.`), [
            `${signIn} ${ui('İşlerim')}${arrow}${ui('Onaylanacak laboratuvar raporları')}${arrow}${code(p.report)}.`,
            'Değerleri ve PDF\'i kontrol edin. Bir sorun varsa gerekçe yazıp geri gönderin.',
            `${ui('Onayla')}. ${msg('Laboratuvar raporu onaylandı; sonuçlar artık lotun KKN 1 değerleri.')} ${esc(c.qa.user)}'e haber verin.`
        ], `<div class="note"><b>Neden:</b> Laboratuvar sonuçlarında dört göz her zaman geçerlidir: Sonucu giren analist onu onaylayamaz.</div>`),

        card('Market personeli', person(c.shop), c.shop.user, flow(`${esc(c.staff.user)}: ${p.ship} kg sevk etti.`, `${esc(c.shopQa.user)}: depolama onayı.`, `${esc(c.shopQa.user)} depolama kaydınızı onaylar.`), [
            `${signIn} Menü ${ui('Sevkiyatlar ve stok')}${arrow}${ui('Gelen sevkiyatlar')}${arrow}"${esc(p.batch)}" satırında ${ui('Teslimi onayla')}. ${msg('Teslim onaylandı; bu miktar artık sizde.')}`,
            `${ui('Elinizdeki partiler')}${arrow}partinin satırında ${ui('Depolama')} sütunundaki ${ui('KKN 10')}${arrow}Sıcaklık ${code(tr(d.suggested('CCP 10|Temperature')))}, Bağıl Nem ${code(tr(d.suggested('CCP 10|Relative Humidity')))}, Kavanozlar karanlıkta muhafaza ediliyor mu? ${code(tr(d.suggested('CCP 10|Are the jars kept in the dark?')))}${arrow}${ui('Kaydet')}.`,
            `${msg('Depolama değerleri kaydedildi.')} ${esc(c.shopQa.user)}'a haber verin.`
        ]),

        card('Market kalite güvence sorumlusu', person(c.shopQa), c.shopQa.user, flow(`${esc(c.shop.user)}: depolama (KKN 10).`, `${esc(c.consumer.user)}: Bal Hikâyesi'nde raf adımı.`, `${esc(c.shop.user)}: O girer, siz onaylarsınız.`), [
            `${signIn} ${ui('İşlerim')}${arrow}${ui('Onaylanacak değerler')}${arrow}"KKN 10 · ${esc(p.batch)}".`,
            'Değerleri kontrol edin (18 °C, %55, karanlıkta).',
            `${ui('Onayla')}. ${msg('KKN kaydı onaylandı.')}`
        ], `<div class="note"><b>Neden:</b> Dört göz markette de geçerli: Depolamayı giren kişi onu onaylayamaz.</div>`),

        card('Tüketici', `${esc(c.consumer.person)} · tüketici hesabı (hazır)`, c.consumer.user, flow(`${esc(c.qa.user)}: parti kesinleşti, QR ekranda.`, `${esc(c.qa.user)}: geri bildirime yanıt.`, 'Yok: Tüketici kayıt onaylamaz.'), [
            'QR\'ı telefonunuzla okutun (ya da bağlantıyı açın): Bal Hikâyesi. Arıcıyı, laboratuvar raporunu ve yolculuğu okuyun.',
            `En altta ${ui('Bu balı aldınız mı?')}${arrow}${ui('Giriş Yap')}${arrow}hesabınızla girin; aynı hikâyeye dönersiniz.`,
            `${ui('Ballarıma kaydet')}${arrow}onay sayfasında yine ${ui('Ballarıma kaydet')}. ${msg('Bal, Ballarım listesine kaydedildi.')}`,
            `Hikâyeye dönün${arrow}${ui('Üreticiye geri bildirim gönder')}${arrow}${ui('Konu nedir?')}${arrow}${ui('Mesajınız (en fazla 1000 karakter)')}${arrow}${ui('Geri bildirim gönder')}.`,
            `Yanıt gelince: ${ui('Ballarım')}${arrow}${ui('Geri bildirimlerim')}${arrow}${ui('Üreticinin yanıtı')}.`
        ], `<div class="note"><b>Not:</b> Birlik adınızı görmez, yalnızca takma kodunuzu (C-…). Mesaja kişisel veri yazmayın.</div>`)
    ];

    return { title: `TOP4 Rol Kartları · Set ${s.n}${h.mask ? ' (önizleme)' : ''}`, body: organizer + cards.join('') };
}
