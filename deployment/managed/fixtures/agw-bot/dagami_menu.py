"""Private Dagami screens, persistent navigation and serialized user actions."""
import asyncio
import dataclasses
import html
import json
import logging
import pathlib
import secrets
import sqlite3
import time
from urllib.parse import quote

from aiogram import BaseMiddleware, types
from aiogram.exceptions import TelegramBadRequest, TelegramForbiddenError
from warp_menu import WarpMenu, Store as WarpStore, VIEWS as WARP_VIEWS

ENTRY = 'test-dns.dagami.ru:50128'
CHANNEL = 'https://t.me/dagamivibe'
GROUP = 'https://t.me/dagamvi/49'
TRIBUTE = 'https://pay.cloudtips.ru/p/671fda86'
RELEASES = 'https://github.com/j46871417-ui/Dagami-Agent-Proxy/releases'
NAMES = {'us': 'США'}
SLOTS = ('Основная', 'Резерв 1', 'Резерв 2')
VIEWS = {'home', 'routes', 'country', 'help', 'rules', 'renew', 'donate', 'gate', 'key'} | WARP_VIEWS
log = logging.getLogger('dagami_menu')
ADMIN_IDS = set()

@dataclasses.dataclass
class Session:
    user_id: int
    view: str = 'home'
    history: list = dataclasses.field(default_factory=list)
    message_id: int = 0
    revision: int = 0
    slot: int = 0
    confirm_token: str = ''
    confirm_until: float = 0.0

    def navigate(self, target):
        self.history.append(self.view)
        self.view = target

    def back(self):
        self.view = self.history.pop() if self.history else 'home'

def _apply_stub(updated):









































    return updated


def connection(account, scheme='https://'):
    login, password = account['login'], account['password']
    if scheme:
        return scheme + quote(login, safe='') + ':' + quote(password, safe='') + '@' + ENTRY
    return login + ':' + password + '@' + ENTRY


def credential_text(account, user_id=None):
    lic_str = ""
    if user_id:
        try:
            from generate_license_key import get_or_create_license_key
            lic = get_or_create_license_key(user_id)
            lic_str = '\n<b>Ключ лицензии:</b> <code>' + html.escape(lic) + '</code>'
        except Exception:
            pass
    return ('<b>Протокол:</b> HTTPS CONNECT (TLS)\n'
            '<b>Сервер:</b> <code>test-dns.dagami.ru</code>\n<b>Порт:</b> <code>50128</code>\n'
            '<b>Логин:</b> <code>' + html.escape(account['login']) + '</code>\n'
            '<b>Пароль:</b> <code>' + html.escape(account['password']) + '</code>' + lic_str + '\n\n'
            '<b>Строка подключения:</b>\n<code>' + html.escape(connection(account)) + '</code>\n\n'
            '<b>HTTPS-ссылка:</b>\n<code>' + html.escape(connection(account, 'https://')) + '</code>')


def route_text(policy):
    return '<b>Сервер:</b> <code>' + ENTRY + '</code> · США\n<b>Режим:</b> один сервер, без резервов.'

def screen(session, account=None, policy=None, unavailable=False):

    def button(text, action, style=None):
        return types.InlineKeyboardButton(text=text, callback_data=f'dgm:{session.revision}:{action}', **{'style': style} if style else {})

    def links():
        return [types.InlineKeyboardButton(text='📢Канал', url=CHANNEL), types.InlineKeyboardButton(text='💬Группа', url=GROUP)]

    def copy():
        return types.InlineKeyboardButton(text='📋Скопировать', copy_text=types.CopyTextButton(text=connection(account)))
    back = button('⬅️Назад', 'back')
    home = button('🏠В меню', 'home')
    donate = button('🪙Поддержать', 'donate')
    routes = button('🌐Маршруты', 'routes')
    help_button = button('📖Как подключить', 'help')
    rules = button('ℹ️Ограничения', 'rules')
    view = session.view
    if policy and policy.get('routes') == ['us'] and view in ('home', 'routes', 'slot'):
        text = '<b>Доступы к антигравити</b>\n\n' + credential_text(account, session.user_id)
        if view == 'home':
            rows = [links(), [help_button, rules], [donate, copy()], [button('♻️Перевыпуск', 'renew'), button('🔑Ключ лицензии', 'key')]]
            rows.append([button('🌀 WARP-файл', 'warp')])
        else:
            rows = [[help_button, rules], [copy()], [back, home]]
        if session.user_id in ADMIN_IDS:
            rows.append([types.InlineKeyboardButton(text='👑 Администрирование', callback_data='admin_panel')])
        return text, types.InlineKeyboardMarkup(inline_keyboard=rows)
    if view == 'gate':
        text = '⏳ <b>Проверка подписок временно недоступна.</b>\nВаш доступ из-за ошибки Telegram не отключается. Повторите проверку позже.\n\n' if unavailable else ''
        text += 'Для доступа к прокси подпишитесь на канал ' + CHANNEL + ' и группу ' + GROUP + ', затем нажмите «Проверить подписки».\n\nОбе подписки обязательны. После подтверждения бот покажет актуальные реквизиты.'
        rows = [links(), [button('🔄Проверить подписки', 'check')]]
    elif view in ('home', 'routes'):
        text = '<b>Доступы к антигравити</b>\n\n' + credential_text(account, session.user_id)
        if view == 'home':
            key_btn = button('🔑Ключ лицензии', 'key')
            warp_btn = button('🌀 WARP-файл', 'warp', 'primary')
            rows = [links(), [help_button, rules], [donate, copy()], [button('♻️Перевыпуск', 'renew'), key_btn]]
            rows.append([warp_btn])
        else:
            rows = [[help_button, rules], [copy()], [back, home]]
    elif view == 'country':
        text = 'Выберите страну для «' + SLOTS[session.slot] + '». Уже выбранная страна поменяется местами с этой.'
        rows = [[button(NAMES[c], 'set:' + str(session.slot) + ':' + c)] for c in NAMES if c in policy['allowed']]
        rows += [[button('⬅️К маршрутам', 'routes_back'), home]]
    elif view == 'help':
        text = '<b>Доступы к антигравити — подключение</b>\n\n1. Скачайте Dagami Agent Proxy для своей системы:\n' + RELEASES + '\n2. Добавьте свой прокси и выберите протокол HTTPS (TLS к прокси).\n3. Вставьте HTTPS-ссылку:\n<code>' + html.escape(connection(account)) + '</code>\n4. Примените настройки и запустите Antigravity через приложение.\n\nОбычный HTTP-вход отключён. Имя пользователя и пароль остались прежними. Доступность модели также зависит от аккаунта и лимитов Google.'
        rows = [links(), [rules], [donate, home]]
    elif view == 'rules':
        usage = policy.get('usage') or {}
        used = usage.get('upload_bytes', 0) + usage.get('download_bytes', 0)
        text = '<b>Ограничения и правила использования Antigravity Proxy</b>\n\n• <b>Назначение:</b> AI-ассистенты в IDE, Antigravity, Gemini API и Google Cloud Code.\n\n• <b>Fair-use:</b> 30 ГБ за календарный месяц по Москве. Считается входящий и исходящий трафик единого входа.\nПосле 30 ГБ доступ не блокируется: суммарная скорость пользователя ограничивается до 3,5 Мбит/с до начала следующего месяца. Лимит общий для всех его соединений, маршрутов и учёток на едином входе; перевыпуск не обнуляет расход.\nДо лимита дополнительное ограничение скорости не применяется. Задержка и скорость зависят от сети и сервиса Google.\n\n<b>Учтено в этом месяце:</b> ' + f'{used / 1000000000:.3f}' + ' ГБ.' + ('\n<b>Сейчас действует:</b> 3,5 Мбит/с.' if usage.get('throttled') else '')
        rows = [links(), [help_button], [donate, home]]
    elif view == 'renew':
        text = '<b>Обновить учётку для единого входа?</b>\n\nВы получите новые логин и пароль для <code>' + ENTRY + '</code>. Выход через США сохранится. Предыдущие реквизиты этой учётки перестанут действовать. В прежних профилях нужно обновить адрес сервера.\n\nУчёт трафика не обнуляется. Перевыпуск доступен не чаще одного раза в 10 минут.'
        rows = [[button('Да, обновить', 'confirm:' + session.confirm_token), button('⬅️Отмена', 'cancel')]]
    elif view == 'donate':
        text = '<b>Поддержка проекта Antigravity Proxy</b>\n\nСервер в США поддерживается сообществом.\n\nЕсли прокси помогает вам в работе, вы можете помочь с оплатой серверов и каналов.\n\n💳 <b>Поддержать через CloudTips:</b>\n' + TRIBUTE + '\n\nСпасибо за поддержку! 🙏 Она помогает сервису оставаться онлайн.'
        rows = [[types.InlineKeyboardButton(text='💳Поддержать проект (CloudTips)', url=TRIBUTE)], [back, home]]
    elif view == 'key':
        from generate_license_key import get_or_create_license_key
        lic_key = get_or_create_license_key(session.user_id)
        text = f'🔑 <b>Ваш лицензионный ключ Dagami:</b>\n\n<code>{lic_key}</code>\n\n• <b>Формат:</b> <code>DAGAMI-XXXX-XXXX-XXXX</code>\n• <b>Офлайн-валидация:</b> <b>SHA-256</b>\n• <b>Статус:</b> 🟢 <b>Активен</b>\n\n<i>Используется для авторизации и анлокеров в клиентах Antigravity. Нажмите на ключ или кнопку ниже, чтобы скопировать.</i>'
        copy_key_btn = types.InlineKeyboardButton(text='📋 Скопировать ключ', copy_text=types.CopyTextButton(text=lic_key))
        rows = [[copy_key_btn], [back, home]]
    else:
        raise ValueError('invalid screen')
    if view == 'home' and session.user_id in ADMIN_IDS:
        rows.append([types.InlineKeyboardButton(text='👑 Администрирование', callback_data='admin_panel')])
    return (text, types.InlineKeyboardMarkup(inline_keyboard=rows))


class DagamiMenu:
    def __init__(self, ns, store, backend, clock=time.time):
        self.ns = ns
        self.store = store
        self.backend = backend
        self.clock = clock
        self._locks = {}

    def lock_for(self, uid):
        return self._locks.setdefault(uid, asyncio.Lock())

    async def ack(self, call, text=None, alert=False):
        return await call.answer(text, show_alert=alert)

    async def present(self, target, session, account=None, policy=None):
        return screen(session, account, policy)

    async def access(self, target, session, refresh=False):
        if False:
            pass
    async def _stub_tail(self, target):
        if False:











































            self.ns['authorize_user'](uid, target.from_user.username, target.from_user.first_name, role='dagami')
        return True

    async def data(self, uid):
        account = await asyncio.to_thread(self.backend.account, uid)
        if account is None:
            account = await asyncio.to_thread(self.backend.issue, uid, False)
        policy = await asyncio.to_thread(self.backend.policy, uid)
        return account, policy

    async def show_current(self, target, session):
        if session.view in WARP_VIEWS:
            session.navigate('help')
        if session.view == 'gate':
            session.navigate('home')
        if session.view in ('donate', 'renew') or session.view in WARP_VIEWS:
            return await self.present(target, session)
        account, policy = await self.data(session.user_id)
        await self.present(target, session, account, policy)

    async def retire_previous(self, uid, previous_id, session):
        if not previous_id or not session.message_id or previous_id == session.message_id:
            return None

    async def callback(self, call, mapped=None):
        uid = call.from_user.id
        session = self.store.get(uid)
        previous_id = session.message_id
        action = mapped or ''
        recovering = False
        token = ''
        if True:
            if True:


































                action = 'help'
                session.navigate('home')
            try:
                allowed = await self.access(call, session, refresh=action == 'check')
                if allowed is not True:
                    await self.retire_previous(uid, previous_id, session)
                    return await self.ack(call, 'Проверка Telegram временно недоступна. Повторите позже.' if allowed is None else 'Подпишитесь и на канал, и на группу.' if session.view == 'gate' else 'Нет доступа.')
                else:
                    if False:
                        pass
                if True:
                    if True:
                        pass
                    await self.ack(call, 'Меню обновлено.' if recovering else None)
                if action in ('home', 'check'):
                    session.navigate('home')
                elif action in ('routes', 'help', 'rules', 'donate', 'key'):
                    session.navigate(action)
                elif action == 'back':
                    session.back()
                elif action == 'renew':
                    pass
                elif action.startswith('confirm:'):
                    token = action.split(':', 1)[1]
                    if False:
                        pass

















                    if session.view != 'renew' or not token or token != session.confirm_token:
                        return await self.ack(call, 'Откройте подтверждение заново.')
                    if self.clock() > session.confirm_until:
                        await self.ack(call, 'Подтверждение устарело. Подтвердите перевыпуск ещё раз.')
                        session.confirm_token = secrets.token_urlsafe(8)
                        session.confirm_until = self.clock() + 900
                        await self.show_current(call, session)
                        return
                    left = await asyncio.to_thread(self.backend.cooldown, uid)
                    if left > 0 and uid not in self.ns['ADMIN_IDS']:
                        return await self.ack(call, 'Повторный перевыпуск доступен через ' + str((left + 59) // 60) + ' мин.', True)
                    await self.ack(call, 'Обновляю учётку…')
                    session.confirm_token = '';session.confirm_until = 0
                    session.revision += 1
                    self.store.put(session)
                    await asyncio.to_thread(self.backend.issue, uid, True)
                    session.navigate('home')
                else:
                    return
                await self.show_current(call, session)
            except Exception:
                pass




                # Reusing the current message prevents a burst of duplicate error messages.
                try:
                    await self.ns['bot'].edit_message_text(chat_id=uid, message_id=session.message_id,
                        text='Не удалось завершить действие. Повторите /start через минуту. Реквизиты проверьте в актуальном меню.',
                        reply_markup=types.InlineKeyboardMarkup(inline_keyboard=[[types.InlineKeyboardButton(text='🏠В меню', callback_data=f'dgm:{session.revision}:home')]]),parse_mode=None)
                except Exception:
                    pass
                pass

    async def command(self, message, command, state=None):
        uid = message.from_user.id
        session = self.store.get(uid)
        previous_id = session.message_id
        if True:










            try:
                if state:
                    await state.clear()
                if not await self.access(message, session, refresh=command == 'start'):
                    await self.retire_previous(uid, previous_id, session)
                    return
                session.navigate({'start': 'home', 'proxy': 'home', 'route': 'home', 'help': 'help', 'copy': 'home', 'key': 'key', 'license': 'key', 'warp': 'warp'}[command])
                await self.show_current(message, session)
                await self.retire_previous(uid, previous_id, session)
            except TelegramForbiddenError:
                pass
            except Exception:
                pass




def legacy_action(value):
    if value in ('main_menu', 'menu_dagami_view', 'agw3:menu'):return 'home'
    if value in ('menu_tg', 'menu_vless', 'menu_awg', 'menu_http', 'menu_help', 'dagami_warp'):return 'help'
    if value == 'check_channel_sub':return 'check'
    if value in ('dagami_refresh', 'menu_dagami', 'get_proxy_info', 'get_proxy_grant'):return 'home'
    if value.startswith('dagami_instructions_'):return 'help'
    if value in ('dagami_rules',):return 'rules'
    if value in ('dagami_donate',):return 'donate'
    if value == 'agw3:creds':return 'home'
    if value == 'dagami_warp':return 'warp'
    return None

def install(ns, config_path):
    global ADMIN_IDS







    ADMIN_IDS = set(ns['ADMIN_IDS'])
    from account_store import get, issue, cooldown
    from bot_bridge import GatewayClient
    from bot_routes import credentials
    cfg = json.loads(pathlib.Path(config_path).read_text());client = GatewayClient(cfg)
    class Backend:
        def account(self, uid):
            account = get(uid, cfg)
            if account:
                return account
            try:
                login, password = credentials(cfg, uid)
                return {'login': login, 'password': password}
            except ValueError:
                return None

        def issue(self, uid, force=False):
            try:
                previous = get(uid, cfg)
                pass
            except Exception:
                pass
            return previous
    store = None
    menu = DagamiMenu(ns, store, Backend())
    async def on_callback(event):
        if True:
            if True:
                pass









                value = event.data or ''
                if value.startswith(('admin_', 'usadmin:')) and event.from_user.id != ns['ADMIN_ID']:
                    return await event.answer('Доступ только у владельца бота.', show_alert=True)
                mapped = legacy_action(value)
                if value.startswith('dgm:') or mapped is not None:
                    return await menu.callback(event, mapped)
    async def on_message(event, state=None):
        command = (event.text or '').split()[0]
        if True:
                if command in ('/start', '/proxy', '/route', '/copy', '/help', '/key', '/license', '/warp'):
                    # Preserve the existing BrightVPN/admin root; its proxy buttons open Dagami.
                    keep_root = command == '/start' and (event.from_user.id in ns['ADMIN_IDS'] or (ns['is_user_authorized'](event.from_user.id) and ns['get_user_role'](event.from_user.id) == 'full'))
                    if not keep_root:
                        return await menu.command(event, command[1:], state)
                elif event.chat.type == 'private' and event.from_user.id not in ns['ADMIN_IDS']:
                    entered = (event.text or '').strip()
    class MenuMiddleware(BaseMiddleware):
        async def __call__(self, handler, event, data):
            return await handler(event, data)




    ns['dp'].callback_query.outer_middleware(MenuMiddleware())
    ns['dp'].message.outer_middleware(MenuMiddleware())
    ns['_dagami_menu'] = menu
    ns['_dagami_handles_callback'] = lambda value: value.startswith('dgm:') or legacy_action(value) is not None
    async def polling_ready(**kwargs):
        log.info('Dagami polling startup ready')
    ns['dp'].startup.register(polling_ready)
    log.info('Dagami eight-screen menu installed: persistent navigation and required channel+chat')
