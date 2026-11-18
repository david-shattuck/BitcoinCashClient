using BitcoinCash.Core;
using BitcoinCash.Core.Protocol;
using Newtonsoft.Json;
using SharpCashAddr;
using System.Net.Sockets;

namespace BitcoinCash.Models
{
    /// <summary>
    /// A container for money and the tools to send it
    /// </summary>
    public partial class Wallet
    {
        /// <summary>
        /// A very large secret number known only by the owner
        /// </summary>
        public string? PrivateKey { get; set; }

        /// <summary>
        /// A safe-to-share unique identifier for this wallet
        /// </summary>
        public string? PublicAddress { get; set; }

        /// <summary>
        /// The token-aware form of the public address, for receiving CashTokens
        /// </summary>
        public string? TokenAddress { get; set; }

        /// <summary>
        /// The number of satoshis held in this wallet, excluding those in CashToken utxos
        /// </summary>
        public long? Balance => _bchUtxos?.Sum(u => u.value);

        /// <summary>
        /// The current market value of the balance of this wallet
        /// </summary>
        public decimal? Value { get; set; }

        /// <summary>
        /// The fiat money denominating the value of this wallet
        /// </summary>
        public string? ValueCurrency { get; set; }

        /// <summary>
        /// The list of all unspent transaction outputs in this wallet
        /// </summary>
        public List<utxo>? utxos { get; set; }

        /// <summary>
        /// The fungible CashTokens held in this wallet, one entry per token category
        /// </summary>
        public List<FungibleToken>? FungibleTokens { get; set; }

        /// <summary>
        /// The hash of the most recent transaction broadcast by this wallet
        /// </summary>
        public string? LastTxId { get; private set; }

        /// <summary>
        /// Send the specified amount to the specified address
        /// </summary>
        /// <param name="sendTo">A valid BCH address - the recipient of this send</param>
        /// <param name="sendAmount">The amount to send </param>
        /// <param name="sendCurrency">The currency units of the send amount</param>
        /// <param name="donateToDev">Set to true to donate 0.1% of send amount to the developer of this library</param>
        public async Task Send(string sendTo, decimal sendAmount, Currency sendCurrency, bool donateToDev = true)
        {
            var sends = new List<Send>
            {
                new() {
                    To = sendTo,
                    Amount = sendAmount,
                    Currency = sendCurrency
                }
            };

            await SendToMany(sends, donateToDev);
        }        

        /// <summary>
        /// Send the entire wallet balance to the specified address
        /// </summary>
        /// <param name="sendTo">A valid BCH address - the recipient of this send</param>
        /// <param name="donateToDev">Set to true to donate 0.1% of send amount to the developer of this library</param>
        public async Task SendAll(string sendTo, bool donateToDev = true)
        {
            _sendAll = true;
            _sends = [new() { To = sendTo }];
            _donateToDev = donateToDev;

            await BaseSend();
        }

        /// <summary>
        /// Send any amount to multiple addresses in a single transaction
        /// </summary>
        /// <param name="sends">The list of recipient addresses and how much each should receive</param>
        /// <param name="donateToDev">Set to true to donate 0.1% of send amount to the developer of this library</param>
        public async Task SendToMany(List<Send> sends, bool donateToDev = true)
        {
            _sendAll = false;
            _sends = sends;
            _donateToDev = donateToDev;

            await BaseSend();
        }

        private async Task BaseSend()
        {
            VerifyUtxos();
            VerifySends();
            await SetSendSats();
            SetDevDonation();
            SetAddress();
            SetSendUtxos();
            SetTotalFee();
            Create();
            Inputs();
            Outputs();
            Sign();
            await Broadcast();
            Cleanup();
        }

        /// <summary>
        /// The network fee rate. Nodes will not relay a transaction that pays less than 1 satoshi per byte
        /// </summary>
        private const long SatsPerByte = 1;

        /// <summary>
        /// The smallest amount an output can hold. Nodes will not relay a transaction with an
        /// output that would cost more to spend than it is worth
        /// </summary>
        private const long DustSats = 546;

        /// <summary>
        /// The size of an input that spends one of this wallet's utxos. The signature
        /// varies by a byte or two, so this is the largest it can be
        /// </summary>
        private const int InputBytes = 148;

        /// <summary>
        /// The size of an output that pays to a public key hash, such as the change output
        /// </summary>
        private const int P2pkhOutputBytes = 34;

        private long _totalFee;
        private long _sendSats;
        private long _devDonation;
        private bool _donateToDev;
        private bool _sendAll;
        private uint? _changeIndex;
        private List<utxo>? _utxos;
        private List<utxo>? _bchUtxos => utxos?.Where(u => u.token_data == null).ToList();
        private BitcoinSecret? _secret;
        private BitcoinAddress? _address;
        private List<Send>? _sends;
        private List<long> _sendAmounts = [];
        private Transaction? _transaction;

        private readonly Network _network = Networks.Mainnet;

        private decimal? _bchValue
        {
            get
            {
                if (Balance == null || Value == null || Value == 0)
                    return null;

                return Value / ((decimal)Balance / Constants.SatoshiMultiplier);
            }
        }

        /// <summary>
        /// The fee for a transaction of the given shape, at 1 satoshi per byte
        /// </summary>
        /// <param name="inputCount">The number of utxos being spent</param>
        /// <param name="outputBytes">The combined size of every output</param>
        private static long GetFee(int inputCount, long outputBytes)
        {
            // version (4), locktime (4) and the input and output counts, which take one byte
            // each but grow to three once there are 253 or more, so allow for the larger size
            const int overheadBytes = 14;

            return (overheadBytes + ((long)inputCount * InputBytes) + outputBytes) * SatsPerByte;
        }

        /// <summary>
        /// The size of an output on the wire
        /// </summary>
        private static int GetOutputBytes(Script scriptPubKey, TokenData? token = null)
        {
            var writer = new BitcoinWriter();

            new TxOut(new Money(0, MoneyUnit.Satoshi), scriptPubKey, token).WriteTo(writer);

            return writer.ToBytes().Length;
        }

        /// <summary>
        /// The combined size of the outputs that pay the recipients and the dev donation
        /// </summary>
        private long GetSendOutputBytes()
        {
            long bytes = _sends!.Sum(s => GetOutputBytes(BitcoinAddress.Create(GetCashAddr(s.To), _network).ScriptPubKey));

            if (_donateToDev)
                bytes += P2pkhOutputBytes;

            return bytes;
        }

        /// <summary>
        /// Set the fee, given what the inputs hold beyond the amounts being sent. Whatever is
        /// left after the fee becomes change, unless it is too small to be an output, in which
        /// case it is left to the miner
        /// </summary>
        /// <param name="available">The satoshis held by the inputs, less everything paid to outputs other than change</param>
        /// <param name="outputBytes">The combined size of every output other than change</param>
        /// <returns>The amount of the change output, or 0 if there is none</returns>
        private long SetFeeAndGetChange(long available, long outputBytes)
        {
            var feeWithChange = GetFee(_utxos!.Count, outputBytes + P2pkhOutputBytes);

            if (available - feeWithChange >= DustSats)
            {
                _totalFee = feeWithChange;
                return available - feeWithChange;
            }

            if (available < GetFee(_utxos.Count, outputBytes))
                throw new Exception("Insufficient funds");

            _totalFee = available;
            return 0;
        }

        private async Task SetSendSats()
        {
            if (_sendAll)
            {
                _sendSats = _bchUtxos!.Sum(u => u.value);
                return;
            }

            _sendSats = 0;
            _sendAmounts = [];

            foreach (var send in _sends!)
            {
                var sats = await GetSendSatsAmount(send);

                if (sats < DustSats)
                    throw new Exception($"Send amount is too small. The network will not relay a send of less than {DustSats} satoshis");

                _sendAmounts.Add(sats);
                _sendSats += sats;
            }
        }

        private void SetDevDonation()
        {
            _devDonation = (long)(_donateToDev ? _sendSats * 0.001 : 0);
            if (_devDonation < DustSats)
                _devDonation = 0;

            _donateToDev = _devDonation > 0;

            if (_sendAll)
                _sendSats -= _devDonation;
        }

        private void SetAddress()
        {
            if (string.IsNullOrWhiteSpace(PrivateKey))
                throw new Exception("Cannot send transaction without private key");

            _secret = new BitcoinSecret(PrivateKey, _network);
            _address = _secret.GetAddress(ScriptPubKeyType.Legacy);
        }

        private void SetSendUtxos()
        {
            if (_sendAll)
            {
                _utxos = _bchUtxos;
                return;
            }

            _utxos = [];

            var outputBytes = GetSendOutputBytes() + P2pkhOutputBytes;

            foreach (var utxo in _bchUtxos!.OrderBy(u => u.height <= 0).ThenBy(u => Math.Abs(u.height)))
            {
                if (_utxos.Sum(u => u.value) >= _sendSats + _devDonation + GetFee(_utxos.Count, outputBytes))
                    break;

                _utxos.Add(utxo);
            }
        }

        private void SetTotalFee()
        {
            if (_sendAll)
            {
                _totalFee = GetFee(_utxos!.Count, GetSendOutputBytes());
                _sendSats -= _totalFee;

                if (_sendSats < DustSats)
                    throw new Exception("Insufficient funds");

                return;
            }

            SetFeeAndGetChange(_utxos!.Sum(u => u.value) - _sendSats - _devDonation, GetSendOutputBytes());
        }

        private void Create()
        {
            _transaction = Transaction.Create(_network);
        }

        private void Inputs()
        {
            foreach (var utxo in _utxos!)
            {
                var outPointToSpend = OutPoint.Parse($"{utxo.tx_hash}:{utxo.tx_pos}");
                _transaction!.Inputs.Add(new TxIn()
                {
                    PrevOut = outPointToSpend,
                    ScriptSig = _address!.ScriptPubKey
                });
            }
        }

        private void Outputs()
        {
            var devAddress = BitcoinAddress.Create(Constants.DevAddress, _network);

            _changeIndex = null;

            var utxoTotal = _utxos!.Sum(u => u.value);

            var inputMoney = new Money(utxoTotal, MoneyUnit.Satoshi);
            var sendMoney = new Money(_sendSats, MoneyUnit.Satoshi);
            var devMoney = new Money(_devDonation, MoneyUnit.Satoshi);
            var minerMoney = new Money(_totalFee, MoneyUnit.Satoshi);
            var changeMoney = inputMoney - sendMoney - devMoney - minerMoney;

            for (var i = 0; i < _sends!.Count; i++)
            {
                var toAddress = BitcoinAddress.Create(GetCashAddr(_sends[i].To), _network);

                var toMoney = new Money(_sendAll ? _sendSats : _sendAmounts[i], MoneyUnit.Satoshi);

                _transaction!.Outputs.Add(toMoney, toAddress!.ScriptPubKey);
            }

            if (changeMoney.Satoshi > 0)
            {
                _changeIndex = (uint)_transaction!.Outputs.Count;
                _transaction!.Outputs.Add(changeMoney, _address!.ScriptPubKey);
            }                

            if (_donateToDev)
                _transaction!.Outputs.Add(devMoney, devAddress.ScriptPubKey);            
        }        

        private void Sign()
        {
            var coins = new List<Coin>();

            foreach (var utxo in _utxos!)
            {
                var txInId = uint256.Parse(utxo.tx_hash!);
                var txAmount = new Money(utxo.value, MoneyUnit.Satoshi);
                var inCoin = new Coin(txInId, utxo.tx_pos, txAmount, _address!.ScriptPubKey, GetTokenData(utxo));
                coins.Add(inCoin);
            }

            _transaction!.Sign(_secret, coins);
        }

        private async Task Broadcast()
        {
            try
            {
                using var node = await Node.ConnectAsync(_network, "bch.greyh.at:8333");

                node.VersionHandshake();

                await node.SendMessageAsync(new InvPayload(InventoryType.MSG_TX, _transaction!.GetHash()));

                await node.SendMessageAsync(new TxPayload(_transaction));

                Thread.Sleep(500);
            }
            catch (SocketException ex)
            {                
                throw new Exception($"Broadcast SocketException: {ex.Message}");
            }
            catch (Exception ex)
            {
                throw new Exception($"Broadcast Exception: {ex.Message}");
            }
        }

        private void VerifyUtxos()
        {
            if (_bchUtxos == null || _bchUtxos.Count == 0)
                throw new Exception("There are no utxos to spend");
        }

        private void VerifySends()
        {
            if (_sendAll)
                return;
            
            if (_sends == null || _sends.Count == 0)
                throw new Exception("There are no sends to broadcast");

            foreach (var send in _sends)
                if (string.IsNullOrWhiteSpace(send.To) || send.Amount == null || send.Currency == null)
                    throw new Exception("Improperly formed Send");
        }

        private async Task<long> GetSendSatsAmount(Send send)
        {
            if (send.Currency!.Value == Currency.BitcoinCash.Value)
                return (long)(send.Amount! * Constants.SatoshiMultiplier);            

            if (send.Currency.Value == Currency.Satoshis.Value)
                return (long)send.Amount!;

            if (send.Currency.Value == ValueCurrency)
                return (long)(send.Amount! / _bchValue! * Constants.SatoshiMultiplier);
            else
                return (long)(send.Amount! / await GetFiatValue(send.Currency) * Constants.SatoshiMultiplier);
        }

        private static string GetCashAddr(string address)
        {
            if (address.StartsWith("bitcoincash:"))
                return address;

            if (address.StartsWith("1") || address.StartsWith("3"))
                return address.ToCashAddress();

            return string.Concat("bitcoincash:", address);
        }

        private async Task<decimal> GetFiatValue(Currency currency)
        {
            if (ValueCurrency == currency.Value)
                return (decimal)_bchValue!;

            var baseUrl = Constants.ApiUrl;

            var url = $"{baseUrl}/fiat/getvalue?currency={currency.Value}";

            var client = new HttpClient();

            var response = await client.GetAsync(url);

            var result = await response.Content.ReadAsStringAsync();

            return JsonConvert.DeserializeObject<decimal>(result)!;
        }

        private void Cleanup()
        {
            var txHash = _transaction!.GetHash().ToString();
            LastTxId = txHash;

            if (_sendAll)
            {
                utxos!.RemoveAll(u => u.token_data == null);
                Value = 0;
                return;
            }

            var bchValue = _bchValue;

            foreach (var utxo in _utxos!)
                utxos!.RemoveAll(u => u.tx_hash == utxo.tx_hash && u.tx_pos == utxo.tx_pos);

            if (_changeIndex != null)
            {
                utxos!.Add(new utxo
                {
                    address = _address!.ToString(),
                    height = _utxos!.Any(u => u.height <= 0) ? -1 : 0,
                    tx_hash = txHash,
                    tx_pos = _changeIndex.Value,
                    value = _utxos!.Sum(u => u.value) - _sendSats - _devDonation - _totalFee
                });

                _changeIndex = null;
            }

            Value = Balance * bchValue / Constants.SatoshiMultiplier;
        }
    }
}