using Microsoft.Extensions.Primitives;
using System.Buffers;
using PeterJuhasz.Text.Markdown.Model;

namespace PeterJuhasz.Text.Markdown.Parsing;

using Segment = StringSegment;

public static partial class Parser
{
	private static readonly SearchValues<char> UserNameCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");
	private static readonly SearchValues<char> HashtagCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-");

	private static readonly SearchValues<char> EmailUserCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-.+_");
	private static readonly SearchValues<char> DomainCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-.");

	/// <summary>
	/// The schemes a URL is recognized by when it is written in text, either bare or between angle brackets.
	/// </summary>
	private static readonly string[] UrlSchemes = ["https", "http"];

	private static readonly SearchValues<char> UriCharacters =SearchValues.Create("abcdefghijklmnopqrstuvwxyzäáëéíúüűöóőABCDEFGHIJKLMNOPQRSTUVWXYZÄÁËÉÍÚÜŰÖÓŐ0123456789-.+_?#%=&/:");
	private static readonly SearchValues<char> EmojiAliasCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789_");
	private static readonly SearchValues<char> FootnoteNumberCharacters = SearchValues.Create("0123456789");

	private static readonly SearchValues<char> WhitespaceOrOpenDelimiter = SearchValues.Create(" ([,\n\t\0");

	private static readonly SearchValues<char> LinkTargetDelimiters = SearchValues.Create([
		SyntaxFacts.LinkUrlEndDelimiter,

		SyntaxFacts.LinkTitleDoubleQuoteDelimiter,
		SyntaxFacts.LinkTitleSingleQuoteDelimiter,
	]);

	private static readonly SearchValues<char> LinkTitleSeparators = SearchValues.Create(" \t");

	internal static readonly SearchValues<char> Delimiters = SearchValues.Create("*_[:;@#`~$<");

	public readonly ref struct InlineParser(Segment inline, NodeType parentNode, NodeType disallowedNodeTypes = default)
	{
		public Enumerator GetEnumerator() => new(inline, parentNode, disallowedNodeTypes);

		public ref struct Enumerator(Segment inline, NodeType parentNode, NodeType disallowedNodeTypes = default)
		{
			private Node _next;
			private int _processedIndex;
			private int _searchIndex;
			private int _lastReturnedIndex;

			public Node Current
			{
				get
				{
					var nextRelativeIndex = _next.FullSegment.ToRelativeOffset(inline);

					if (_lastReturnedIndex < nextRelativeIndex)
					{
						var precedingTextNode = new Node(NodeType.Text, inline.Subsegment(_lastReturnedIndex..nextRelativeIndex));
						_lastReturnedIndex = nextRelativeIndex;
						return precedingTextNode;
					}

					_lastReturnedIndex = nextRelativeIndex + _next.FullSegment.Length;
					return _next;
				}
			}

			public bool MoveNext()
			{
				// reached end of document
				if (_lastReturnedIndex == inline.Length)
				{
					_next = default;
					return false;
				}

				// preceding text not returned yet
				if (_next.FullSegment.HasValue && _lastReturnedIndex <= _next.FullSegment.ToRelativeOffset(inline))
				{
					return true;
				}

				_searchIndex = _processedIndex;

				while (_searchIndex < inline.Length)
				{
					// find next delimiter
					var nextRelativeDelimiterIndex = inline.AsSpan(_searchIndex).IndexOfAny(Delimiters);
					if (nextRelativeDelimiterIndex == -1)
					{
						var remaining2 = inline.Subsegment(_processedIndex);
						_next = new(NodeType.Text, remaining2);
						_processedIndex = inline.Length;
						return true;
					}

					var nextDelimiterIndex = _searchIndex + nextRelativeDelimiterIndex;
					if (SyntaxFacts.IsEscaped(inline, nextDelimiterIndex))
					{
						// an escaped '$' is a single character, so the character after it must still be checked (e.g. \$**100**)
						_searchIndex = nextDelimiterIndex + (inline[nextDelimiterIndex] == SyntaxFacts.InlineMathDelimiter ? 1 : 2);
						continue;
					}

					var delimiter = inline[nextDelimiterIndex];

					switch (delimiter)
					{
						// bold or italic
						case SyntaxFacts.BoldOrItalic:
							{
								var isBold = inline.PeekNextSafe(nextDelimiterIndex) == SyntaxFacts.BoldOrItalic;

								// resolve indeterminate
								var isIndeterminate = isBold && inline.PeekNextSafe(nextDelimiterIndex, 2) == SyntaxFacts.BoldOrItalic;
								if (isIndeterminate)
								{
									var endIndex = inline.IndexOfNonEscaped(SyntaxFacts.BoldOrItalic, nextDelimiterIndex + 1 + SyntaxFacts.Bold.Length);
									if (endIndex == -1)
									{
										_searchIndex = nextDelimiterIndex + 1;
										continue;
									}

									isBold = inline.PeekNextSafe(endIndex) == SyntaxFacts.BoldOrItalic;
								}

								// bold
								if (isBold && TryParseBold(inline.Subsegment(nextDelimiterIndex), out var bold) && !disallowedNodeTypes.HasFlag(NodeType.Bold))
								{
									_next = bold;
									_processedIndex = bold.FullSegment.ToRelativeOffset(inline) + bold.FullSegment.Length;
									return true;
								}

								// italic
								else if (TryParseItalic(inline.Subsegment(nextDelimiterIndex), out var italic) && !disallowedNodeTypes.HasFlag(NodeType.Italic))
								{
									_next = italic;
									_processedIndex = italic.FullSegment.ToRelativeOffset(inline) + italic.FullSegment.Length;
									return true;
								}

								break;
							}

						// underlined
						case SyntaxFacts.Underlined when TryParseUnderline(inline.Subsegment(nextDelimiterIndex), out var node) && !disallowedNodeTypes.HasFlag(NodeType.Underline):
							{
								_next = node;
								_processedIndex = node.FullSegment.ToRelativeOffset(inline) + node.FullSegment.Length;
								return true;
							}

						// strikethrough
						case SyntaxFacts.Strikethrough when TryParseStrikethrough(inline.Subsegment(nextDelimiterIndex), out var node) && !disallowedNodeTypes.HasFlag(NodeType.Strikethrough):
							{
								_next = node;
								_processedIndex = node.FullSegment.ToRelativeOffset(inline) + node.FullSegment.Length;
								return true;
							}

						// image, which is a link marked by the character before it, so that character
						// must not be consumed by the previous node yet, nor be escaped
						case SyntaxFacts.LinkTextStartDelimiter when nextDelimiterIndex - 1 >= _processedIndex && !SyntaxFacts.IsEscaped(inline, nextDelimiterIndex - 1) && TryParseImage(inline.Subsegment(nextDelimiterIndex - 1), out var image) && !disallowedNodeTypes.HasFlag(NodeType.Image):
							{
								_next = image;
								_processedIndex = image.FullSegment.ToRelativeOffset(inline) + image.FullSegment.Length;
								return true;
							}

						// link
						case SyntaxFacts.LinkTextStartDelimiter when TryParseLink(inline.Subsegment(nextDelimiterIndex), out var node) && !disallowedNodeTypes.HasFlag(NodeType.Link):
							{
								_next = node;
								_processedIndex = node.FullSegment.ToRelativeOffset(inline) + node.FullSegment.Length;
								return true;
							}

						// checkbox
						case SyntaxFacts.CheckboxStartDelimiter when TryParseCheckbox(inline.Subsegment(nextDelimiterIndex), out var node) && parentNode is NodeType.UnorderedListItem or NodeType.OrderedListItem && !disallowedNodeTypes.HasFlag(NodeType.Checkbox):
							{
								_next = node;
								_processedIndex = node.FullSegment.ToRelativeOffset(inline) + node.FullSegment.Length;
								return true;
							}

						// footnote reference
						case SyntaxFacts.LinkTextStartDelimiter when TryParseFootnoteReference(inline.Subsegment(nextDelimiterIndex), out var footnote) && !disallowedNodeTypes.HasFlag(NodeType.FootnoteReference):
							{
								_next = footnote;
								_processedIndex = footnote.FullSegment.ToRelativeOffset(inline) + footnote.FullSegment.Length;
								return true;
							}

						// e-mail
						case SyntaxFacts.MentionDelimiter when TryParseEmailAddressAtAt(inline.Subsegment(_processedIndex), nextDelimiterIndex - _processedIndex, out var node) && !disallowedNodeTypes.HasFlag(NodeType.EmailAddress):
							{
								_next = node;
								_processedIndex = node.FullSegment.ToRelativeOffset(inline) + node.FullSegment.Length;
								return true;
							}

						// mention
						case SyntaxFacts.MentionDelimiter when TryParseMention(inline.Subsegment(nextDelimiterIndex), out var code) && !disallowedNodeTypes.HasFlag(NodeType.Mention):
							{
								_next = code;
								_processedIndex = code.FullSegment.ToRelativeOffset(inline) + code.FullSegment.Length;
								return true;
							}

						// hashtag
						case SyntaxFacts.HashtagDelimiter when TryParseHashtag(inline.Subsegment(nextDelimiterIndex), out var code) && !disallowedNodeTypes.HasFlag(NodeType.Hashtag):
							{
								_next = code;
								_processedIndex = code.FullSegment.ToRelativeOffset(inline) + code.FullSegment.Length;
								return true;
							}

						// url, either bare or between angle brackets
						case SyntaxFacts.UrlColon when TryParseUrlAtColon(inline.Subsegment(_processedIndex), nextDelimiterIndex - _processedIndex, out var url) && !disallowedNodeTypes.HasFlag(url.Type):
							{
								_next = url;
								_processedIndex = url.FullSegment.ToRelativeOffset(inline) + url.FullSegment.Length;
								return true;
							}

						// emoji smiley
						case SyntaxFacts.EmojiSmileyDelimiter1 or
							 SyntaxFacts.EmojiSmileyDelimiter2 when
							 TryParseEmojiSmiley(inline.Subsegment(nextDelimiterIndex), out var alias) && !disallowedNodeTypes.HasFlag(NodeType.EmojiSmiley):
							{
								_next = alias;
								_processedIndex = alias.FullSegment.ToRelativeOffset(inline) + alias.FullSegment.Length;
								return true;
							}

						// emoji alias
						case SyntaxFacts.EmojiDelimiter when TryParseEmojiAlias(inline.Subsegment(nextDelimiterIndex), out var alias) && !disallowedNodeTypes.HasFlag(NodeType.EmojiAlias):
							{
								_next = alias;
								_processedIndex = alias.FullSegment.ToRelativeOffset(inline) + alias.FullSegment.Length;
								return true;
							}

						// code
						case SyntaxFacts.InlineCodeDelimiter when TryParseInlineCode(inline.Subsegment(nextDelimiterIndex), out var code) && !disallowedNodeTypes.HasFlag(NodeType.InlineCode):
							{
								_next = code;
								_processedIndex = code.FullSegment.ToRelativeOffset(inline) + code.FullSegment.Length;
								return true;
							}

						// math
						case SyntaxFacts.InlineMathDelimiter when TryParseInlineMath(inline.Subsegment(nextDelimiterIndex), out var math) && !disallowedNodeTypes.HasFlag(NodeType.InlineMath):
							{
								_next = math;
								_processedIndex = math.FullSegment.ToRelativeOffset(inline) + math.FullSegment.Length;
								return true;
							}

						// comment
						case SyntaxFacts.Comment when TryParseInlineComment(inline.Subsegment(nextDelimiterIndex), out var comment) && !disallowedNodeTypes.HasFlag(NodeType.InlineComment):
							{
								_next = comment;
								_processedIndex = comment.FullSegment.ToRelativeOffset(inline) + comment.FullSegment.Length;
								return true;
							}
					}

					_searchIndex = nextDelimiterIndex + 1;
				}

				var remaining = inline.Subsegment(_processedIndex);
				_next = new(NodeType.Text, remaining);
				_processedIndex = inline.Length;
				return true;
			}

		}
	}

	internal static bool TryParseItalic(Segment inline, out Node node)
	{
		var endIndex = inline.IndexOfNonEscaped(SyntaxFacts.Italic, 1) + 1;
		if (endIndex == 0)
		{
			node = default;
			return false;
		}

		var segment = inline.Subsegment(..endIndex);
		node = new(NodeType.Italic, segment);
		return true;
	}

	internal static bool TryParseBold(Segment inline, out Node node)
	{
		var endIndex = inline.IndexOfNonEscaped(SyntaxFacts.Bold, SyntaxFacts.Bold.Length);
		if (endIndex == -1)
		{
			node = default;
			return false;
		}

		endIndex += SyntaxFacts.Bold.Length;
		var segment = inline.Subsegment(..endIndex);
		node = new(NodeType.Bold, segment);
		return true;
	}

	/// <summary>
	/// Parses an underlined text, whose delimiters are recognized only at word boundaries, so that names like
	/// <c>first_second_third</c> are left intact.
	/// </summary>
	internal static bool TryParseUnderline(Segment inline, out Node node)
	{
		// an underscore inside or at the end of a word can't open
		if (IsWordCharacter(inline.PeekPreviousOutOfBoundsSafe()))
		{
			node = default;
			return false;
		}

		// an underscore inside or at the start of a word can't close, so look for a later one
		var closingIndex = inline.IndexOfNonEscaped(SyntaxFacts.Underlined, 1);
		while (closingIndex != -1 && IsWordCharacter(inline.PeekNextSafe(closingIndex)))
		{
			closingIndex = inline.IndexOfNonEscaped(SyntaxFacts.Underlined, closingIndex + 1);
		}

		if (closingIndex == -1)
		{
			node = default;
			return false;
		}

		var segment = inline.Subsegment(..(closingIndex + 1));
		node = new(NodeType.Underline, segment);
		return true;
	}

	// an underscore counts as a part of the word, so that a run of them inside a name is not a boundary either
	private static bool IsWordCharacter(char ch) => Char.IsLetterOrDigit(ch) || ch == SyntaxFacts.Underlined;

	internal static bool TryParseStrikethrough(Segment inline, out Node node)
	{
		var endIndex = inline.IndexOfNonEscaped(SyntaxFacts.Strikethrough, 1) + 1;
		if (endIndex == 0)
		{
			node = default;
			return false;
		}

		// a tilde before whitespace can't open, and a tilde after whitespace can't close, like in "~2% or ~5 mg", where it means approximately
		if (Char.IsWhiteSpace(inline[1]) || Char.IsWhiteSpace(inline[endIndex - 2]))
		{
			node = default;
			return false;
		}

		var segment = inline.Subsegment(..endIndex);
		node = new(NodeType.Strikethrough, segment);
		return true;
	}

	internal static bool TryParseLink(Segment inline, out Node node)
	{
		var textEndIndex = inline.IndexOfNonEscaped(SyntaxFacts.LinkTextEndDelimiter, 1);
		if (textEndIndex == -1)
		{
			node = default;
			return false;
		}

		if (inline.PeekNextSafe(textEndIndex) != SyntaxFacts.LinkUrlStartDelimiter)
		{
			node = default;
			return false;
		}

		var urlStartIndex = textEndIndex + 1;
		var urlEndIndex = IndexOfLinkTargetEnd(inline, urlStartIndex + 1);
		if (urlEndIndex == -1)
		{
			node = default;
			return false;
		}

		urlEndIndex += 1;
		var segment = inline.Subsegment(..urlEndIndex);
		node = new(NodeType.Link, segment);
		return true;
	}

	/// <summary>
	/// Parses an image, which is written as a link marked by an exclamation mark, like <c>![alt text](url "title")</c>.
	/// </summary>
	/// <remarks>
	/// The alternative text is not parsed as inline content, as it is never shown as formatted text.
	/// </remarks>
	internal static bool TryParseImage(Segment inline, out Node node)
	{
		if (inline.Length == 0 || inline[0] != SyntaxFacts.ImageStartDelimiter)
		{
			node = default;
			return false;
		}

		if (!TryParseLink(inline.Subsegment(1), out var link))
		{
			node = default;
			return false;
		}

		node = new(NodeType.Image, inline.Subsegment(..(link.FullSegment.Length + 1)));
		return true;
	}

	/// <summary>
	/// Finds the closing delimiter of a link target, which may hold a quoted title after the URL, like <c>(url "title")</c>.
	/// </summary>
	/// <remarks>
	/// A quoted title may contain the closing delimiter itself, so quoted sections are skipped over.
	/// </remarks>
	private static int IndexOfLinkTargetEnd(Segment inline, int start)
	{
		var index = start;

		while (index < inline.Length)
		{
			var relativeIndex = inline.AsSpan(index).IndexOfAny(LinkTargetDelimiters);
			if (relativeIndex == -1)
			{
				return -1;
			}

			index += relativeIndex;

			if (SyntaxFacts.IsEscaped(inline, index))
			{
				index++;
				continue;
			}

			var delimiter = inline[index];
			if (delimiter == SyntaxFacts.LinkUrlEndDelimiter)
			{
				return index;
			}

			// a title is separated from the URL by whitespace, any other quote is just a part of the URL
			if (!LinkTitleSeparators.Contains(inline.PeekPreviousSafe(index)))
			{
				index++;
				continue;
			}

			// skip over the quoted title, because it may contain the closing delimiter,
			// but an unclosed quote is just a part of the URL
			var closingQuoteIndex = inline.IndexOfNonEscaped(delimiter, index + 1);
			index = closingQuoteIndex == -1 ? index + 1 : closingQuoteIndex + 1;
		}

		return -1;
	}

	internal static bool TryParseMention(Segment inline, out Node node)
	{
		var previous = inline.PeekPreviousOutOfBoundsSafe();
		if (!WhitespaceOrOpenDelimiter.Contains(previous))
		{
			node = default;
			return false;
		}

		if (!Char.IsLetter(inline.PeekNextSafe()))
		{
			node = default;
			return false;
		}

		var length = inline.AsSpan(1).CountWhile(UserNameCharacters);
		var endIndex = 1 + length;
		var segment = inline.Subsegment(..endIndex);
		node = new(NodeType.Mention, segment);
		return true;
	}

	internal static bool TryParseHashtag(Segment inline, out Node node)
	{
		var previous = inline.PeekPreviousOutOfBoundsSafe();
		if (!WhitespaceOrOpenDelimiter.Contains(previous))
		{
			node = default;
			return false;
		}

		if (!Char.IsLetter(inline.PeekNextSafe()))
		{
			node = default;
			return false;
		}

		var length = inline.AsSpan(1).CountWhile(HashtagCharacters);
		var endIndex = 1 + length;
		var segment = inline.Subsegment(..endIndex);
		node = new(NodeType.Hashtag, segment);
		return true;
	}

	internal static bool TryParseInlineCode(Segment inline, out Node node)
	{
		var previous = inline.PeekPreviousOutOfBoundsSafe();
		if (!WhitespaceOrOpenDelimiter.Contains(previous))
		{
			node = default;
			return false;
		}

		var endIndex = inline.IndexOfNonEscaped(SyntaxFacts.InlineCodeDelimiter, 1) + 1;
		if (endIndex == 0)
		{
			node = default;
			return false;
		}

		var segment = inline.Subsegment(..endIndex);
		if (segment.Length == 2)
		{
			node = default;
			return false;
		}

		node = new(NodeType.InlineCode, segment);
		return true;
	}

	internal static bool TryParseInlineMath(Segment inline, out Node node)
	{
		var previous = inline.PeekPreviousOutOfBoundsSafe();
		if (!WhitespaceOrOpenDelimiter.Contains(previous))
		{
			node = default;
			return false;
		}

		// opening delimiter must be followed by a non-whitespace character
		if (inline.Length < 3 || Char.IsWhiteSpace(inline[1]) || inline[1] == SyntaxFacts.InlineMathDelimiter)
		{
			node = default;
			return false;
		}

		var endIndex = inline.IndexOfNonEscaped(SyntaxFacts.InlineMathDelimiter, 1);
		if (endIndex == -1)
		{
			node = default;
			return false;
		}

		// closing delimiter must be preceded by a non-whitespace character, and must not be followed by a digit (e.g. $5 and $10)
		if (Char.IsWhiteSpace(inline[endIndex - 1]) || Char.IsDigit(inline.PeekNextSafe(endIndex)))
		{
			node = default;
			return false;
		}

		endIndex += 1;
		var segment = inline.Subsegment(..endIndex);
		node = new(NodeType.InlineMath, segment);
		return true;
	}

	/// <summary>
	/// Parses a comment which sits among the text of a block, like <c>text &lt;!-- remark --&gt; text</c>.
	/// </summary>
	/// <remarks>
	/// A comment which is not closed runs to the end of the text it is written in, just like a block level one
	/// runs to the end of the document, so that what an author meant to hide is never rendered.
	/// </remarks>
	internal static bool TryParseInlineComment(Segment inline, out Node node)
	{
		if (!inline.StartsWith(SyntaxFacts.CommentStartDelimiter, StringComparison.Ordinal))
		{
			node = default;
			return false;
		}

		var contentStartIndex = SyntaxFacts.CommentStartDelimiter.Length;
		var commentEndIndex = inline.AsSpan(contentStartIndex).IndexOf(SyntaxFacts.CommentEndDelimiter, StringComparison.Ordinal);

		var segment = commentEndIndex == -1
			? inline
			: inline.Subsegment(..(contentStartIndex + commentEndIndex + SyntaxFacts.CommentEndDelimiter.Length));

		node = new(NodeType.InlineComment, segment);
		return true;
	}

	internal static bool TryParseEmojiAlias(Segment inline, out Node node)
	{
		var previous = inline.PeekPreviousOutOfBoundsSafe();
		if (!WhitespaceOrOpenDelimiter.Contains(previous))
		{
			node = default;
			return false;
		}

		var endIndex = inline.IndexOf(SyntaxFacts.EmojiDelimiter, 1) + 1;
		if (endIndex == 0)
		{
			node = default;
			return false;
		}

		var segment = inline.Subsegment(..endIndex);
		if (segment.AsSpan()[1..^1].ContainsAnyExcept(EmojiAliasCharacters))
		{
			node = default;
			return false;
		}

		node = new(NodeType.EmojiAlias, segment);
		return true;
	}

	/// <summary>
	/// The most digits a footnote number may be written with, which is what an <see cref="Int32"/> still holds.
	/// </summary>
	private const int MaxFootnoteDigitCount = 10;

	/// <summary>
	/// Parses a reference to a footnote, which is a number between its markers, like <c>[^1]</c>.
	/// </summary>
	/// <remarks>
	/// Only a number is accepted, and it is written without any whitespace of its own.
	/// </remarks>
	internal static bool TryParseFootnoteReference(Segment inline, out Node node)
	{
		if (!TryReadFootnoteMarker(inline, out var markerLength, out _))
		{
			node = default;
			return false;
		}

		node = new(NodeType.FootnoteReference, inline.Subsegment(..markerLength));
		return true;
	}

	/// <summary>
	/// Reads the marker a footnote opens with, like <c>[^1]</c>, and the number it declares.
	/// </summary>
	private static bool TryReadFootnoteMarker(Segment segment, out int markerLength, out int number)
	{
		markerLength = 0;
		number = 0;

		if (!segment.StartsWith(SyntaxFacts.FootnoteStartDelimiter, StringComparison.Ordinal))
		{
			return false;
		}

		// the number is written as digits only, and there is at least one of them
		var numberStartIndex = SyntaxFacts.FootnoteStartDelimiter.Length;
		var digitCount = segment.AsSpan(numberStartIndex).CountWhile(FootnoteNumberCharacters);
		if (digitCount is 0 or > MaxFootnoteDigitCount)
		{
			return false;
		}

		// the number is closed on the marker, and nothing but digits is written between the markers
		var numberEndIndex = numberStartIndex + digitCount;
		if (segment.IndexSafe(numberEndIndex) != SyntaxFacts.FootnoteEndDelimiter)
		{
			return false;
		}

		// a number which is written with as many digits as an Int32 holds may still be larger than one
		if (!Int32.TryParse(segment.AsSpan(numberStartIndex, digitCount), out number))
		{
			return false;
		}

		markerLength = numberEndIndex + 1;
		return true;
	}

	internal static bool TryParseCheckbox(Segment inline, out Node node)
	{
		var closeDelimiter = inline.PeekNextSafe(relative: 2);
		if (closeDelimiter != SyntaxFacts.CheckboxEndDelimiter)
		{
			node = default;
			return false;
		}

		var content = inline.PeekNextSafe(relative: 1);
		if (content is not (SyntaxFacts.CheckboxEmptyDelimiter or SyntaxFacts.CheckboxCheckedDelimiter))
		{
			node = default;
			return false;
		}

		var segment = inline.Subsegment(..3);
		node = new(NodeType.Checkbox, segment);
		return true;
	}

	internal static bool TryParseEmailAddressAtAt(Segment inline, int atIndex, out Node node)
	{
		if (!Char.IsLetter(inline.PeekNextSafe(atIndex)))
		{
			node = default;
			return false;
		}

		if (!Char.IsLetterOrDigit(inline.PeekPreviousSafe(atIndex)))
		{
			node = default;
			return false;
		}

		// e-mail
		var startIndex = atIndex - inline.AsSpan(0, atIndex).CountWhileBackwards(EmailUserCharacters);
		var endIndex = atIndex + 1 + inline.AsSpan(atIndex + 1).CountWhile(DomainCharacters);

		var segment = inline.Subsegment(startIndex..endIndex);
		node = new(NodeType.EmailAddress, segment);
		return true;
	}

	internal static bool TryParseUrlAtColon(Segment inline, int colonIndex, out Node node)
	{
		if (inline.PeekNextSafe(colonIndex, 2) != SyntaxFacts.UrlSlash || inline.PeekNextSafe(colonIndex, 1) != SyntaxFacts.UrlSlash)
		{
			node = default;
			return false;
		}

		if (!TryReadUrlScheme(inline.AsSpan(0, colonIndex), out var schemeLength))
		{
			node = default;
			return false;
		}

		var startIndex = colonIndex - schemeLength;
		var endIndex = colonIndex + 3 + inline.AsSpan(colonIndex + 3).CountWhile(UriCharacters);
		if (inline.PeekPreviousSafe(startIndex) == SyntaxFacts.AngleBracketUrlStartDelimiter &&
			!SyntaxFacts.IsEscaped(inline, startIndex - 1) &&
			inline.IndexSafe(endIndex) == SyntaxFacts.AngleBracketUrlEndDelimiter)
		{
			node = new(NodeType.AngleBracketUrl, inline.Subsegment((startIndex - 1)..(endIndex + 1)));
			return true;
		}

		var segment = inline.Subsegment(startIndex..endIndex);
		node = new(NodeType.Url, segment);
		return true;
	}

	/// <summary>
	/// Reads the scheme a URL is written with, which ends right before its colon, like <c>https</c> of <c>https://example.org</c>.
	/// </summary>
	private static bool TryReadUrlScheme(ReadOnlySpan<char> textBeforeColon, out int schemeLength)
	{
		foreach (var scheme in UrlSchemes)
		{
			if (textBeforeColon.EndsWith(scheme, StringComparison.OrdinalIgnoreCase))
			{
				schemeLength = scheme.Length;
				return true;
			}
		}

		schemeLength = 0;
		return false;
	}


	public static Segment GetBoldContent(this Node node) => node.FullSegment.Subsegment(SyntaxFacts.Bold.Length..^SyntaxFacts.Bold.Length);
	public static Segment GetItalicContent(this Node node) => node.FullSegment.Subsegment(1..^1);
	public static Segment GetUnderlineContent(this Node node) => node.FullSegment.Subsegment(1..^1);
	public static Segment GetStrikethroughContent(this Node node) => node.FullSegment.Subsegment(1..^1);
	public static int GetHeadingLevel(this Node node) => node.FullSegment.AsSpan().TrimStart().CommonPrefixLength("######"); // TODO: better implementation
	public static Segment GetHeadingContent(this Node node) => node.FullSegment.Subsegment(node.GetHeadingLevel()..).Trim(); // TODO: better implementation
	public static Segment GetBlockQuoteContent(this Node node) => node.FullSegment.Subsegment(1..).Trim(); // HACK
	public static Segment GetLinkContent(this Node node) => node.FullSegment.Subsegment(1..node.GetLinkTextEndIndex());

	/// <summary>
	/// Gets the type an alert declares on its first line, like <c>NOTE</c> of <c>&gt; [!NOTE]</c>.
	/// </summary>
	public static Segment GetAlertType(this Node node)
	{
		var typeStartIndex = SyntaxFacts.AlertStartDelimiter.Length;
		return node.FullSegment.Subsegment(typeStartIndex..node.FullSegment.IndexOf(SyntaxFacts.AlertEndDelimiter, typeStartIndex));
	}

	/// <summary>
	/// Gets the body of an alert, which is everything below the line its type is declared on, still quoted.
	/// </summary>
	public static Segment GetAlertContent(this Node node)
	{
		var lineEnd = node.FullSegment.IndexOf('\n') + 1;

		// the alert declares its type and carries nothing else
		if (lineEnd == 0)
		{
			return Segment.Empty;
		}

		return node.FullSegment.Subsegment(lineEnd);
	}

	/// <summary>
	/// Gets the contents of a comment, which is everything between its delimiters, like <c>remark</c> of <c>&lt;!-- remark --&gt;</c>.
	/// </summary>
	/// <remarks>
	/// A comment which is not closed carries everything up to where it ends.
	/// </remarks>
	public static Segment GetComment(this Node node)
	{
		var content = node.FullSegment.Subsegment(SyntaxFacts.CommentStartDelimiter.Length);

		if (content.EndsWith(SyntaxFacts.CommentEndDelimiter, StringComparison.Ordinal))
		{
			content = content.Subsegment(..^SyntaxFacts.CommentEndDelimiter.Length);
		}

		return content.Trim();
	}

	/// <summary>
	/// Gets the summary of a collapsible block, which is what stays visible when it is collapsed,
	/// like <c>title</c> of <c>&lt;summary&gt;title&lt;/summary&gt;</c>.
	/// </summary>
	/// <returns><see langword="false"/> if the block declares no summary at all, in which case the renderer picks one.</returns>
	public static bool TryGetDetailsSummary(this Node node, out Segment summary) => TryReadDetailsSummary(node.GetDetailsInner(), out summary, out _);

	/// <summary>
	/// Gets the content of a collapsible block, which is everything written below its summary, still to be parsed as blocks.
	/// </summary>
	public static Segment GetDetailsContent(this Node node)
	{
		var inner = node.GetDetailsInner();
		return TryReadDetailsSummary(inner, out _, out var contentStartIndex)
			? inner.Subsegment(contentStartIndex).Trim()
			: inner.Trim();
	}

	/// <summary>
	/// Gets everything a collapsible block holds between its own tags, summary included.
	/// </summary>
	private static Segment GetDetailsInner(this Node node) =>
		node.FullSegment.Subsegment(SyntaxFacts.DetailsStartDelimiter.Length..^SyntaxFacts.DetailsEndDelimiter.Length);

	/// <summary>
	/// Reads the summary a collapsible block opens with, and tells where the content which follows it begins.
	/// </summary>
	/// <remarks>
	/// The summary is the first thing written in the block, so a summary tag written anywhere below the content
	/// is nothing but content itself. A summary which is never closed is not one either.
	/// </remarks>
	private static bool TryReadDetailsSummary(Segment inner, out Segment summary, out int contentStartIndex)
	{
		// only the whitespace the block is laid out with may come before the summary
		var summaryStartIndex = inner.Length - inner.TrimStart().Length;
		if (!inner.AsSpan(summaryStartIndex).StartsWith(SyntaxFacts.SummaryStartDelimiter, StringComparison.Ordinal))
		{
			summary = default;
			contentStartIndex = 0;
			return false;
		}

		summaryStartIndex += SyntaxFacts.SummaryStartDelimiter.Length;
		var summaryEndIndex = inner.AsSpan(summaryStartIndex).IndexOf(SyntaxFacts.SummaryEndDelimiter, StringComparison.Ordinal);
		if (summaryEndIndex == -1)
		{
			summary = default;
			contentStartIndex = 0;
			return false;
		}
		summaryEndIndex += summaryStartIndex; // account for the tag it is opened with

		summary = inner.Subsegment(summaryStartIndex..summaryEndIndex).Trim();
		contentStartIndex = summaryEndIndex + SyntaxFacts.SummaryEndDelimiter.Length;
		return true;
	}

	/// <summary>
	/// Gets the content of a figure, which is everything written between its fences, still to be parsed as blocks.
	/// </summary>
	public static Segment GetFigureContent(this Node node)
	{
		var firstLineEndIndex = node.FullSegment.IndexOf('\n');
		var lastLineStartIndex = node.FullSegment.LastIndexOf('\n');
		return node.FullSegment.Subsegment(firstLineEndIndex..lastLineStartIndex).Trim();
	}

	/// <summary>
	/// Gets the caption of a figure, which is written on the line it is closed on, like <c>caption</c> of <c>^^^ caption</c>.
	/// </summary>
	/// <returns><see langword="false"/> if the figure declares no caption at all.</returns>
	public static bool TryGetFigureCaption(this Node node, out Segment caption)
	{
		var captionStartIndex = node.FullSegment.LastIndexOf('\n') + 1 + SyntaxFacts.FigureDelimiter.Length;
		caption = node.FullSegment.Subsegment(captionStartIndex).Trim();
		return caption.Length > 0;
	}

	/// <summary>
	/// Gets the number a footnote declares, like <c>1</c> of <c>[^1]</c> or of <c>[^1]: content</c>.
	/// </summary>
	public static int GetFootnoteNumber(this Node node)
	{
		var numberStartIndex = SyntaxFacts.FootnoteStartDelimiter.Length;
		var numberEndIndex = node.FullSegment.IndexOf(SyntaxFacts.FootnoteEndDelimiter, numberStartIndex);
		return Int32.Parse(node.FullSegment.AsSpan(numberStartIndex, numberEndIndex - numberStartIndex));
	}

	/// <summary>
	/// Gets the content written for a footnote, which is everything past the separator, like <c>content</c> of <c>[^1]: content</c>.
	/// </summary>
	public static Segment GetFootnoteContent(this Node node)
	{
		// the separator follows the marker the number is closed with
		var contentStartIndex = node.FullSegment.IndexOf(SyntaxFacts.FootnoteEndDelimiter) + 2;
		return node.FullSegment.Subsegment(contentStartIndex).Trim();
	}

	/// <summary>
	/// Gets the alternative text of an image, like <c>alt text</c> of <c>![alt text](url)</c>.
	/// </summary>
	public static Segment GetImageAltText(this Node node) => node.FullSegment.Subsegment(2..node.GetImageAltTextEndIndex());

	/// <summary>
	/// Gets the URL and the optional title of an image in a single pass.
	/// </summary>
	public static void GetImageTarget(this Node node, out Segment url, out Segment title) =>
		SplitLinkTarget(node.FullSegment.Subsegment((node.GetImageAltTextEndIndex() + 2)..^1), out url, out title);

	/// <summary>
	/// Gets the index of the delimiter which closes the alternative text of an image.
	/// </summary>
	private static int GetImageAltTextEndIndex(this Node node) => node.FullSegment.IndexOfNonEscaped(SyntaxFacts.LinkTextEndDelimiter, 2);

	/// <summary>
	/// Gets the URL of a link, without its optional title.
	/// </summary>
	public static Segment GetLinkUrl(this Node node)
	{
		SplitLinkTarget(node.GetLinkTarget(), out var url, out _);
		return url;
	}

	/// <summary>
	/// Gets the optional title of a link, or an empty segment if it has none.
	/// </summary>
	public static Segment GetLinkTitle(this Node node)
	{
		SplitLinkTarget(node.GetLinkTarget(), out _, out var title);
		return title;
	}

	/// <summary>
	/// Gets the URL and the optional title of a link in a single pass.
	/// </summary>
	public static void GetLinkTarget(this Node node, out Segment url, out Segment title) => SplitLinkTarget(node.GetLinkTarget(), out url, out title);

	/// <summary>
	/// Gets the target of a link, which is everything between its URL delimiters, like <c>url "title"</c>.
	/// </summary>
	private static Segment GetLinkTarget(this Node node) => node.FullSegment.Subsegment((node.GetLinkTextEndIndex() + 2)..^1);

	/// <summary>
	/// Gets the index of the delimiter which closes the text of a link.
	/// </summary>
	private static int GetLinkTextEndIndex(this Node node) => node.FullSegment.IndexOfNonEscaped(SyntaxFacts.LinkTextEndDelimiter, 1);

	/// <summary>
	/// Splits the target of a link into its URL and its optional title, like <c>url "title"</c>.
	/// </summary>
	private static void SplitLinkTarget(Segment target, out Segment url, out Segment title)
	{
		// the title is separated from the URL by whitespace
		var separatorIndex = target.AsSpan().IndexOfAny(LinkTitleSeparators);
		if (separatorIndex == -1)
		{
			url = target;
			title = Segment.Empty;
			return;
		}

		var titleStartIndex = separatorIndex + target.AsSpan(separatorIndex).CountWhile(LinkTitleSeparators);
		if (titleStartIndex == target.Length)
		{
			url = target;
			title = Segment.Empty;
			return;
		}

		// the title is quoted, and it is the last thing in the target
		var quote = target[titleStartIndex];
		if (quote is not (SyntaxFacts.LinkTitleDoubleQuoteDelimiter or SyntaxFacts.LinkTitleSingleQuoteDelimiter))
		{
			url = target;
			title = Segment.Empty;
			return;
		}

		var titleEndIndex = target.Length - 1 - target.AsSpan().CountWhileBackwards(LinkTitleSeparators);
		if (titleEndIndex <= titleStartIndex || target[titleEndIndex] != quote || SyntaxFacts.IsEscaped(target, titleEndIndex))
		{
			url = target;
			title = Segment.Empty;
			return;
		}

		url = target.Subsegment(..separatorIndex);
		title = target.Subsegment((titleStartIndex + 1)..titleEndIndex);
	}

	public static Segment GetAngleBracketUrl(this Node node) => node.FullSegment.Subsegment(1..^1);

	public static Segment GetEmbedScheme(this Node node) => node.FullSegment.Subsegment(2..node.FullSegment.IndexOf(':'));
	public static Segment GetEmbedId(this Node node) => node.FullSegment.Subsegment((node.FullSegment.IndexOf(':') + SyntaxFacts.EmbedSchemeDelimiter.Length)..^1);
	public static Segment GetMentionedUser(this Node node) => node.FullSegment.Subsegment(1);
	public static Segment GetHashtag(this Node node) => node.FullSegment.Subsegment(1);
	public static Segment GetUnorderedListItemContent(this Node node) => node.GetListItemMarkerLine().Subsegment(1).Trim();
	public static Segment GetOrderedListItemContent(this Node node)
	{
		var line = node.GetListItemMarkerLine();
		return line.Subsegment(line.IndexOf(SyntaxFacts.OrderedListDot) + 1).Trim();
	}

	/// <summary>
	/// Gets the lines written below the marker of a list item, which carry the blocks nested into it, still to be parsed as blocks.
	/// </summary>
	/// <remarks>
	/// The line break the item ends with is trimmed, just like the end of a document is, so it is not mistaken for an empty line.
	/// </remarks>
	public static Segment GetListItemNestedContent(this Node node) => node.FullSegment.IndexOf('\n') switch
	{
		-1 => Segment.Empty,
		var lineEndIndex => node.FullSegment.Subsegment(lineEndIndex + 1).TrimEnd(),
	};

	/// <summary>
	/// Gets the line the marker of a list item is written on, without the indentation it is written with.
	/// </summary>
	private static Segment GetListItemMarkerLine(this Node node) => node.FullSegment.IndexOf('\n') switch
	{
		-1 => node.FullSegment.Trim(),
		var lineEndIndex => node.FullSegment.Subsegment(..lineEndIndex).Trim(),
	};

	public static Segment GetInlineCode(this Node node) => node.FullSegment.Subsegment(1..^1);
	public static Segment GetCode(this Node node)
	{
		var tickCount = node.FullSegment.AsSpan().IndexOfAnyExcept(SyntaxFacts.InlineCodeDelimiter);
		var lineEnd = node.FullSegment.IndexOf('\n', tickCount) + 1;
		var endIndex = node.FullSegment.Length - (1 + tickCount);
		if (endIndex < lineEnd)
		{
			return Segment.Empty;
		}

		return node.FullSegment.Subsegment(lineEnd..endIndex).TrimEnd();
	}

	public static Segment GetCodeLanguage(this Node node)
	{
		var tickCount = node.FullSegment.AsSpan().IndexOfAnyExcept(SyntaxFacts.InlineCodeDelimiter);
		var lineEnd = node.FullSegment.IndexOf('\n', tickCount);

		return node.FullSegment.Subsegment(tickCount..lineEnd).Trim();
	}

	public static Segment GetInlineMath(this Node node) => node.FullSegment.Subsegment(1..^1);
	public static Segment GetMath(this Node node)
	{
		var lineEnd = node.FullSegment.IndexOf('\n') + 1;

		// single line
		if (lineEnd == 0)
		{
			return node.FullSegment.Subsegment(SyntaxFacts.MathBlockDelimiter.Length..^SyntaxFacts.MathBlockDelimiter.Length).Trim();
		}

		// multiple lines
		var endIndex = node.FullSegment.Length - (1 + SyntaxFacts.MathBlockDelimiter.Length);
		if (endIndex < lineEnd)
		{
			return Segment.Empty;
		}

		return node.FullSegment.Subsegment(lineEnd..endIndex).TrimEnd();
	}

	/// <summary>
	/// Gets the raw contents of a front matter block, which is everything between its fences.
	/// </summary>
	public static Segment GetFrontMatter(this Node node)
	{
		var lineEnd = node.FullSegment.IndexOf('\n') + 1;
		var delimiter = GetFrontMatterDelimiter(node.FullSegment[0])!;
		var endIndex = node.FullSegment.Length - (1 + delimiter.Length);
		if (endIndex < lineEnd)
		{
			return Segment.Empty;
		}

		return node.FullSegment.Subsegment(lineEnd..endIndex).TrimEnd();
	}

	/// <summary>
	/// Gets the format the contents of a front matter block are written in, which is told by its fence.
	/// </summary>
	public static FrontMatterFormat GetFrontMatterFormat(this Node node) => node.FullSegment[0] switch
	{
		SyntaxFacts.YamlFrontMatter => FrontMatterFormat.Yaml,
		SyntaxFacts.TomlFrontMatter => FrontMatterFormat.Toml,
		SyntaxFacts.JsonFrontMatter => FrontMatterFormat.Json,
		_ => throw new NotSupportedException()
	};

	public static Segment GetEmojiAlias(this Node node) => node.FullSegment.Subsegment(1..^1);
	public static bool GetCheckboxState(this Node node) => node.FullSegment[1] != SyntaxFacts.CheckboxEmptyDelimiter;

	/// <summary>
	/// Reads the alignment a cell of a separator row declares, like <c>:--</c>, <c>:-:</c> or <c>--:</c>.
	/// </summary>
	/// <returns>The declared alignment, or <c>null</c> if the cell doesn't declare any.</returns>
	public static TableCellAlignment? GetTableCellAlignment(this Node node)
	{
		var span = node.FullSegment.AsSpan();

		return (span.StartsWith(SyntaxFacts.TableAlignment), span.EndsWith(SyntaxFacts.TableAlignment)) switch
		{
			(true, true) => TableCellAlignment.Center,
			(true, false) => TableCellAlignment.Left,
			(false, true) => TableCellAlignment.Right,
			_ => null
		};
	}
}